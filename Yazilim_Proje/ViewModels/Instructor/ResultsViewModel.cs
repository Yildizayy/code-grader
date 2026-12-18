using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using ProgLab.Core;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

public class ExamFilterOption
{
    public int ExamId { get; init; }
    public string ExamTitle { get; init; } = "";
    public int StudentCount { get; init; }

    public string DisplayText => ExamId == 0
        ? $"Tüm Sınavlar ({StudentCount})"
        : $"{ExamTitle} (ID: {ExamId}) — {StudentCount} Öğrenci";
}

/// <summary>
/// Öğrencinin sınav kağıdındaki tek bir sorunun detaylı görünüm ve manuel puanlama modeli.
/// </summary>
public class SubmissionQuestionItemViewModel : ObservableObject
{
    private static readonly CultureInfo TurkishCulture = new("tr-TR");

    private readonly Action? _onChanged;
    private double? _manualScore;
    private double? _initialManualScore;
    private string _scoreInputText = "";
    private string _instructorNote = "";
    private string _initialInstructorNote = "";
    private string _scoreValidationError = "";
    private bool _isInitializing;

    public int QuestionId { get; init; }
    public int QuestionNumber { get; init; }
    public string QuestionTypeBadge { get; init; } = "";
    public string QuestionText { get; init; } = "";
    public string StudentAnswer { get; init; } = "";
    public string CorrectAnswer { get; init; } = "";
    public bool IsCoding { get; init; }
    public bool IsMissingAnswerKey { get; init; }
    public bool HasCorrectAnswer => !IsCoding && !string.IsNullOrWhiteSpace(CorrectAnswer);
    public string CompilerOutput { get; init; } = "";
    public bool HasCompilerOutput => !string.IsNullOrWhiteSpace(CompilerOutput);
    public string StatusText { get; init; } = "";
    public string StatusBackground { get; init; } = "#FFE8F4FD";
    public string StatusForeground { get; init; } = "#FF0066CC";

    /// <summary>Sistemin otomatik hesapladığı orijinal soru puanı.</summary>
    public double AutoPoints { get; init; }

    /// <summary>Sorunun sınavdaki maksimum puan ağırlığı.</summary>
    public double MaxPoints { get; init; }

    /// <summary>Eğitmenin manuel olarak verdiği puan; null ise otomatik puan geçerlidir.</summary>
    public double? ManualScore
    {
        get => _manualScore;
        private set
        {
            if (Nullable.Equals(_manualScore, value))
                return;

            _manualScore = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsManualOverride));
            OnPropertyChanged(nameof(EffectivePoints));
            OnPropertyChanged(nameof(EarnedPoints));
            OnPropertyChanged(nameof(ScoreBadgeText));
            OnPropertyChanged(nameof(ScoreTooltipText));
            OnPropertyChanged(nameof(HasDirtyChanges));
        }
    }

    public double? InitialManualScore => _initialManualScore;
    public string InitialInstructorNote => _initialInstructorNote;

    public double InitialEffectivePoints => _initialManualScore ?? AutoPoints;
    public double EffectivePoints => _manualScore ?? AutoPoints;
    public double EarnedPoints => EffectivePoints;
    public bool IsManualOverride => _manualScore.HasValue;

    public string AutoPointsHint => $"Otomatik: {FormatPoint(AutoPoints)}";
    public string MaxPointsDisplay => $"/ {FormatPoint(MaxPoints)} Puan";
    public string ScoreBadgeText => FormatScoreBadge(EffectivePoints, MaxPoints);

    public string ScoreTooltipText => HasScoreValidationError
        ? ScoreValidationError
        : IsManualOverride
            ? $"Manuel puan: {FormatPoint(EffectivePoints)} / {FormatPoint(MaxPoints)} (Otomatik: {FormatPoint(AutoPoints)})"
            : $"Otomatik puan: {FormatPoint(AutoPoints)} / {FormatPoint(MaxPoints)} — Düzenlemek için tıklayın";

    public string ScoreInputText
    {
        get => _scoreInputText;
        set
        {
            if (!Set(ref _scoreInputText, value))
                return;

            if (_isInitializing)
                return;

            ValidateAndApplyScoreInput(value);
            _onChanged?.Invoke();
        }
    }

    public string ScoreValidationError
    {
        get => _scoreValidationError;
        private set
        {
            if (Set(ref _scoreValidationError, value))
            {
                OnPropertyChanged(nameof(HasScoreValidationError));
                OnPropertyChanged(nameof(ScoreTooltipText));
            }
        }
    }

    public bool HasScoreValidationError => !string.IsNullOrWhiteSpace(ScoreValidationError);

    public string InstructorNote
    {
        get => _instructorNote;
        set
        {
            string safe = value ?? "";
            if (!Set(ref _instructorNote, safe))
                return;

            OnPropertyChanged(nameof(HasInstructorNote));
            OnPropertyChanged(nameof(HasDirtyChanges));

            if (!_isInitializing)
                _onChanged?.Invoke();
        }
    }

    public bool HasInstructorNote => !string.IsNullOrWhiteSpace(InstructorNote);

    public bool HasScoreChangedFromSaved =>
        !NullableDoubleEquals(_manualScore, _initialManualScore);

    public bool HasNoteChangedFromSaved =>
        !string.Equals((_instructorNote ?? "").Trim(), (_initialInstructorNote ?? "").Trim(), StringComparison.Ordinal);

    public bool HasDirtyChanges => HasScoreChangedFromSaved || HasNoteChangedFromSaved;

    public ICommand RevertToAutoCommand { get; }

    public SubmissionQuestionItemViewModel(
        double autoPoints,
        double maxPoints,
        double? initialManualScore,
        string? initialInstructorNote,
        Action? onChanged)
    {
        _onChanged = onChanged;
        AutoPoints = Math.Round(Math.Clamp(autoPoints, 0.0, Math.Max(0.0, maxPoints)), 1);
        MaxPoints = Math.Round(Math.Max(0.0, maxPoints), 1);

        _isInitializing = true;
        try
        {
            _initialManualScore = initialManualScore.HasValue
                ? Math.Round(Math.Clamp(initialManualScore.Value, 0.0, MaxPoints), 1)
                : null;
            _manualScore = _initialManualScore;
            _initialInstructorNote = (initialInstructorNote ?? "").Trim();
            _instructorNote = _initialInstructorNote;
            _scoreInputText = FormatPoint(EffectivePoints);
        }
        finally
        {
            _isInitializing = false;
        }

        RevertToAutoCommand = new RelayCommand(RevertToAuto);
    }

    private void ValidateAndApplyScoreInput(string? raw)
    {
        string trimmed = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            ScoreValidationError = $"0 ile {FormatPoint(MaxPoints)} arasında geçerli bir puan girin.";
            return;
        }

        // Hem virgül (,) hem nokta (.) ondalık ayracını kabul et
        string normalized = trimmed.Replace(',', '.');
        if (!double.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double parsed) ||
            double.IsNaN(parsed) || double.IsInfinity(parsed))
        {
            ScoreValidationError = $"Geçersiz sayı biçimi (0 - {FormatPoint(MaxPoints)} arası girin).";
            return;
        }

        if (parsed < 0.0 || parsed > MaxPoints + 0.0001)
        {
            ScoreValidationError = $"Puan 0 ile {FormatPoint(MaxPoints)} arasında olmalıdır.";
            return;
        }

        ScoreValidationError = "";
        double rounded = Math.Round(Math.Clamp(parsed, 0.0, MaxPoints), 1);
        ManualScore = Math.Abs(rounded - AutoPoints) < 0.001 ? null : rounded;
    }

    private void RevertToAuto()
    {
        ScoreValidationError = "";
        ManualScore = null;

        _isInitializing = true;
        try
        {
            ScoreInputText = FormatPoint(AutoPoints);
        }
        finally
        {
            _isInitializing = false;
        }

        OnPropertyChanged(nameof(HasDirtyChanges));
        _onChanged?.Invoke();
    }

    public void CommitSavedState()
    {
        _initialManualScore = _manualScore;
        _initialInstructorNote = (_instructorNote ?? "").Trim();
        _isInitializing = true;
        try
        {
            ScoreInputText = FormatPoint(EffectivePoints);
        }
        finally
        {
            _isInitializing = false;
        }
        OnPropertyChanged(nameof(HasDirtyChanges));
    }

    public static string FormatPoint(double value)
    {
        bool whole = Math.Abs(value - Math.Round(value)) < 0.001;
        return value.ToString(whole ? "0" : "0.0", TurkishCulture);
    }

    private static string FormatScoreBadge(double earned, double max)
    {
        bool bothWhole = Math.Abs(earned - Math.Round(earned)) < 0.001 &&
                         Math.Abs(max - Math.Round(max)) < 0.001;
        string format = bothWhole ? "0" : "0.0";
        return $"{earned.ToString(format, TurkishCulture)} / {max.ToString(format, TurkishCulture)} Puan";
    }

    private static bool NullableDoubleEquals(double? a, double? b)
    {
        if (!a.HasValue && !b.HasValue) return true;
        if (!a.HasValue || !b.HasValue) return false;
        return Math.Abs(a.Value - b.Value) < 0.001;
    }
}

/// <summary>
/// Sınav sonuçları listesini ve seçilen öğrencinin soru bazlı cevap kağıdını yöneten ViewModel.
/// </summary>
public class ResultsViewModel : ObservableObject, IDisposable
{
    public const string AllDatesLabel = "Tüm Tarihler";
    private static readonly CultureInfo TurkishCulture = new("tr-TR");

    private readonly List<Submission> _allSubmissions = new();
    private bool _isUpdatingFilters;
    private bool _bypassUnsavedPrompt;

    public ObservableCollection<Submission> Submissions { get; } = new();
    public ObservableCollection<SubmissionQuestionItemViewModel> SelectedPaperItems { get; } = new();
    public ObservableCollection<string> AvailableDates { get; } = new();
    public ObservableCollection<ExamFilterOption> AvailableExams { get; } = new();

    private string _selectedDate = AllDatesLabel;
    public string SelectedDate
    {
        get => _selectedDate;
        set
        {
            if (Set(ref _selectedDate, value) && !_isUpdatingFilters)
            {
                UpdateExamFilterOptions();
                ApplyFilters();
            }
        }
    }

    private ExamFilterOption? _selectedExamFilter;
    public ExamFilterOption? SelectedExamFilter
    {
        get => _selectedExamFilter;
        set
        {
            if (Set(ref _selectedExamFilter, value) && !_isUpdatingFilters)
            {
                ApplyFilters();
            }
        }
    }

    public string FilteredStudentSummary => $"Listelenen Öğrenci: {Submissions.Count}";

    private Submission? _selectedSubmission;
    public Submission? SelectedSubmission
    {
        get => _selectedSubmission;
        set
        {
            if (ReferenceEquals(_selectedSubmission, value))
                return;

            // Kaydedilmemiş manuel puan/not değişikliği varken başka öğrenciye geçiliyorsa onay iste
            if (!_bypassUnsavedPrompt && _selectedSubmission != null && HasUnsavedChanges)
            {
                if (!ConfirmDiscardUnsavedChanges())
                {
                    Application.Current?.Dispatcher?.InvokeAsync(() => OnPropertyChanged(nameof(SelectedSubmission)));
                    return;
                }
            }

            if (Set(ref _selectedSubmission, value))
            {
                OnPropertyChanged(nameof(HasSelectedSubmission));
                OnPropertyChanged(nameof(HasNoSelectedSubmission));
                OnPropertyChanged(nameof(IsSelectedEvaluated));
                BuildExamPaper(value);
                NotifyDirtyAndActionProperties();
            }
        }
    }

    public bool HasSelectedSubmission => SelectedSubmission != null;
    public bool HasNoSelectedSubmission => SelectedSubmission == null;
    public bool IsSelectedEvaluated => SelectedSubmission?.IsEvaluated == true;
    public bool HasUnsavedChanges => SelectedPaperItems.Any(i => i.HasDirtyChanges);
    public bool HasValidationErrors => SelectedPaperItems.Any(i => i.HasScoreValidationError);

    public string EvaluateButtonText => HasUnsavedChanges
        ? "💾 Değişiklikleri Kaydet & Onayla"
        : IsSelectedEvaluated
            ? "✓ Değerlendirme Yapıldı"
            : "Değerlendirme Yapıldı";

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

    private string _exportStatus = "";
    public string ExportStatus
    {
        get => _exportStatus;
        set
        {
            if (Set(ref _exportStatus, value))
                OnPropertyChanged(nameof(HasExportStatus));
        }
    }

    public bool HasExportStatus => !string.IsNullOrWhiteSpace(ExportStatus);

    public ICommand RefreshCommand { get; }
    public ICommand ExportCsvCommand { get; }
    public ICommand MarkEvaluatedCommand { get; }
    public ICommand ClosePaperCommand { get; }
    public ICommand ClearFiltersCommand { get; }

    public ResultsViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Sonuçlar ekranına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        RefreshCommand = new RelayCommand(ReloadWithGuard);
        ExportCsvCommand = new RelayCommand(ExportFilteredSubmissionsToCsv);
        MarkEvaluatedCommand = new RelayCommand(MarkSelectedAsEvaluated);
        ClosePaperCommand = new RelayCommand(TryClosePaper);
        ClearFiltersCommand = new RelayCommand(() =>
        {
            _isUpdatingFilters = true;
            _selectedDate = AllDatesLabel;
            OnPropertyChanged(nameof(SelectedDate));
            UpdateExamFilterOptions();
            _selectedExamFilter = AvailableExams.FirstOrDefault();
            OnPropertyChanged(nameof(SelectedExamFilter));
            _isUpdatingFilters = false;
            ApplyFilters();
        });

        // Ağ üzerinden yeni bir öğrenci gönderimi geldiğinde Sonuçlar ekranını canlı olarak yenile
        AppServices.SubmissionsChanged += OnSubmissionsChanged;

        Reload();
    }

    private void OnSubmissionsChanged(Submission _) =>
        Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            // Eğitmen aktif olarak puan düzenliyorsa kaydedilmemiş değişikliklerini ezme
            if (HasUnsavedChanges)
                return;
            Reload();
        });

    public void Dispose() => AppServices.SubmissionsChanged -= OnSubmissionsChanged;

    private void ReloadWithGuard()
    {
        if (HasUnsavedChanges && !ConfirmDiscardUnsavedChanges())
            return;

        Reload();
    }

    private void TryClosePaper()
    {
        if (SelectedSubmission == null)
            return;

        if (HasUnsavedChanges && !ConfirmDiscardUnsavedChanges())
            return;

        _bypassUnsavedPrompt = true;
        try
        {
            SelectedSubmission = null;
        }
        finally
        {
            _bypassUnsavedPrompt = false;
        }
    }

    private static bool ConfirmDiscardUnsavedChanges()
    {
        var result = MessageBox.Show(
            "Bu sınav kağıdında kaydedilmemiş manuel puan değişiklikleri veya eğitmen notları var.\n\nKaydetmeden kapatmak istiyor musunuz?",
            "Kaydedilmemiş Değişiklikler",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        return result == MessageBoxResult.Yes;
    }

    private void NotifyDirtyAndActionProperties()
    {
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(HasValidationErrors));
        OnPropertyChanged(nameof(IsSelectedEvaluated));
        OnPropertyChanged(nameof(EvaluateButtonText));
    }

    private double ComputeLivePaperTotalScore()
    {
        if (SelectedPaperItems.Count == 0)
            return SelectedSubmission?.Score ?? 0.0;

        double totalWeight = SelectedPaperItems.Sum(i => i.MaxPoints);
        if (totalWeight <= 0)
            return 0.0;

        double earned = SelectedPaperItems.Sum(i => Math.Clamp(i.EffectivePoints, 0.0, i.MaxPoints));
        return Math.Round(earned / totalWeight * 100.0, 1);
    }

    private void OnPaperItemChanged()
    {
        UpdateLivePaperSummary();
        NotifyDirtyAndActionProperties();
    }

    private void UpdateLivePaperSummary()
    {
        if (SelectedSubmission == null)
            return;

        double liveScore = ComputeLivePaperTotalScore();
        int manualCount = SelectedPaperItems.Count(i => i.IsManualOverride);
        string manualSuffix = manualCount > 0 ? $"  (✎ {manualCount} Manuel)" : "";
        SelectedPaperSummary =
            $"Öğrenci: {SelectedSubmission.StudentName}   |   Okul No: {SelectedSubmission.DisplayStudentNumber}   |   Toplam Puan: {liveScore:F1}{manualSuffix}   |   Gönderim: {SelectedSubmission.SubmittedAt:dd.MM.yyyy HH:mm:ss}";
    }

    private void Reload()
    {
        int? previousId = SelectedSubmission?.Id;
        _allSubmissions.Clear();

        var allExams = AppServices.Exams.GetAll().ToDictionary(e => e.Id);
        var allSubmissions = AppServices.Submissions.GetAll();

        foreach (var s in allSubmissions)
        {
            if (allExams.TryGetValue(s.ExamId, out var exam))
            {
                s.ExamTitle = exam.Title;
                var questions = exam.QuestionIds
                    .Select(id => AppServices.Questions.GetById(id))
                    .Where(q => q != null)
                    .Cast<Question>()
                    .ToList();

                foreach (var q in questions)
                {
                    if (q.Type == QuestionType.Classic)
                    {
                        var matchingAns = s.Answers.FirstOrDefault(a => a.QuestionId == q.Id);
                        string effectiveKey = SqliteQuestionRepository.ResolveEffectiveAnswerKey(q, matchingAns);
                        if (!string.IsNullOrWhiteSpace(effectiveKey))
                            q.AnswerKey = effectiveKey;
                    }
                }

                if (questions.Count > 0)
                {
                    double recalculation = AppServices.Scoring.Score(exam, questions, s.Answers, exam.Weights ?? AppServices.Weights);
                    if (Math.Abs(s.Score - recalculation) > 0.05)
                    {
                        s.Score = recalculation;
                        try { AppServices.Submissions.UpdateScore(s.Id, s.Score); } catch { }
                    }
                }
            }

            _allSubmissions.Add(s);
        }

        _isUpdatingFilters = true;

        string prevDate = _selectedDate;
        AvailableDates.Clear();
        AvailableDates.Add(AllDatesLabel);
        foreach (var dateStr in _allSubmissions
            .Select(s => s.SubmittedAt.Date)
            .Distinct()
            .OrderByDescending(d => d)
            .Select(d => d.ToString("dd.MM.yyyy")))
        {
            AvailableDates.Add(dateStr);
        }

        _selectedDate = AvailableDates.Contains(prevDate) ? prevDate : AllDatesLabel;
        OnPropertyChanged(nameof(SelectedDate));

        UpdateExamFilterOptions();
        _isUpdatingFilters = false;

        ApplyFilters();

        if (previousId.HasValue)
        {
            _bypassUnsavedPrompt = true;
            try
            {
                SelectedSubmission = Submissions.FirstOrDefault(s => s.Id == previousId.Value);
            }
            finally
            {
                _bypassUnsavedPrompt = false;
            }
        }
    }

    private void UpdateExamFilterOptions()
    {
        int previousExamId = SelectedExamFilter?.ExamId ?? 0;

        IEnumerable<Submission> dateFiltered = _allSubmissions;
        if (!string.IsNullOrWhiteSpace(SelectedDate) && SelectedDate != AllDatesLabel)
        {
            dateFiltered = dateFiltered.Where(s => s.SubmittedAt.ToString("dd.MM.yyyy") == SelectedDate);
        }

        var groupedExams = dateFiltered
            .GroupBy(s => s.ExamId)
            .Select(g =>
            {
                var first = g.First();
                string title = string.IsNullOrWhiteSpace(first.ExamTitle) ? $"Sınav #{g.Key}" : first.ExamTitle;
                return new ExamFilterOption
                {
                    ExamId = g.Key,
                    ExamTitle = title,
                    StudentCount = g.Count()
                };
            })
            .OrderByDescending(x => x.ExamId)
            .ToList();

        AvailableExams.Clear();
        AvailableExams.Add(new ExamFilterOption
        {
            ExamId = 0,
            ExamTitle = "Tüm Sınavlar",
            StudentCount = dateFiltered.Count()
        });

        foreach (var opt in groupedExams)
            AvailableExams.Add(opt);

        _selectedExamFilter = AvailableExams.FirstOrDefault(e => e.ExamId == previousExamId)
            ?? AvailableExams.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedExamFilter));
    }

    private void ApplyFilters()
    {
        int? previousId = SelectedSubmission?.Id;

        IEnumerable<Submission> query = _allSubmissions;

        if (!string.IsNullOrWhiteSpace(SelectedDate) && SelectedDate != AllDatesLabel)
        {
            query = query.Where(s => s.SubmittedAt.ToString("dd.MM.yyyy") == SelectedDate);
        }

        if (SelectedExamFilter != null && SelectedExamFilter.ExamId > 0)
        {
            query = query.Where(s => s.ExamId == SelectedExamFilter.ExamId);
            query = query
                .OrderBy(s => s.StudentName, StringComparer.Create(TurkishCulture, true))
                .ThenBy(s => s.StudentNumber)
                .ThenBy(s => s.SubmittedAt);
        }
        else
        {
            query = query
                .OrderByDescending(s => s.SubmittedAt)
                .ThenBy(s => s.StudentName, StringComparer.Create(TurkishCulture, true));
        }

        Submissions.Clear();
        foreach (var s in query)
            Submissions.Add(s);

        OnPropertyChanged(nameof(FilteredStudentSummary));

        if (previousId.HasValue)
        {
            var match = Submissions.FirstOrDefault(s => s.Id == previousId.Value);
            if (!ReferenceEquals(match, SelectedSubmission))
            {
                _bypassUnsavedPrompt = true;
                try
                {
                    SelectedSubmission = match;
                }
                finally
                {
                    _bypassUnsavedPrompt = false;
                }
            }
        }
    }

    private void MarkSelectedAsEvaluated()
    {
        if (SelectedSubmission == null) return;

        if (HasValidationErrors)
        {
            MessageBox.Show(
                "Lütfen kırmızı ile işaretlenen geçersiz soru puanlarını 0 ile maksimum puan arasında olacak şekilde düzeltin.",
                "Geçersiz Puan Girişi",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var submission = SelectedSubmission;
        double newTotalScore = ComputeLivePaperTotalScore();
        bool hadChanges = HasUnsavedChanges;

        var dirtyItems = SelectedPaperItems.Where(i => i.HasDirtyChanges).ToList();
        var overridesToSave = dirtyItems
            .Select(i => (i.QuestionId, i.ManualScore, (i.InstructorNote ?? "").Trim()))
            .ToList();

        try
        {
            if (overridesToSave.Count > 0)
            {
                AppServices.Submissions.SaveManualOverrides(submission.Id, overridesToSave, newTotalScore, isEvaluated: true);
            }
            else
            {
                if (Math.Abs(submission.Score - newTotalScore) > 0.05)
                    AppServices.Submissions.UpdateScore(submission.Id, newTotalScore);
                AppServices.Submissions.SetEvaluated(submission.Id, true);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Değişiklikler kaydedilirken hata oluştu:\n{ex.Message}", "Kayıt Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Bellek içi modeli ve Audit Log kayıtlarını güncelle
        foreach (var item in dirtyItems)
        {
            double oldPoints = item.InitialEffectivePoints;
            double newPoints = item.EffectivePoints;
            string cleanNote = (item.InstructorNote ?? "").Trim();

            var ans = submission.Answers.FirstOrDefault(a => a.QuestionId == item.QuestionId);
            if (ans == null)
            {
                ans = new Answer { QuestionId = item.QuestionId };
                submission.Answers.Add(ans);
            }
            ans.ManualScore = item.ManualScore;
            ans.InstructorNote = cleanNote;

            if (item.HasScoreChangedFromSaved)
            {
                string modeLabel = item.IsManualOverride ? "Manuel" : "Otomatik Puana Dönüldü";
                string noteText = string.IsNullOrWhiteSpace(cleanNote) ? "Yok" : cleanNote;
                AppServices.Logs.Log(
                    $"Sınav manuel puan düzenlemesi ({modeLabel}): " +
                    $"Sınav #{submission.ExamId} | Öğrenci: {submission.StudentName} (Öğrenci No: {submission.DisplayStudentNumber}) | " +
                    $"Soru #{item.QuestionNumber} (Soru ID: {item.QuestionId}) | " +
                    $"Puan: {SubmissionQuestionItemViewModel.FormatPoint(oldPoints)} -> {SubmissionQuestionItemViewModel.FormatPoint(newPoints)} / {SubmissionQuestionItemViewModel.FormatPoint(item.MaxPoints)} | " +
                    $"Eğitmen Notu: {noteText}");
            }
            else if (item.HasNoteChangedFromSaved)
            {
                string noteText = string.IsNullOrWhiteSpace(cleanNote) ? "(Silindi)" : cleanNote;
                AppServices.Logs.Log(
                    $"Sınav eğitmen notu güncellendi: " +
                    $"Sınav #{submission.ExamId} | Öğrenci: {submission.StudentName} (Öğrenci No: {submission.DisplayStudentNumber}) | " +
                    $"Soru #{item.QuestionNumber} (Soru ID: {item.QuestionId}) | " +
                    $"Eğitmen Notu: {noteText}");
            }

            item.CommitSavedState();
        }

        submission.Score = newTotalScore;
        submission.IsEvaluated = true;

        UpdateLivePaperSummary();
        NotifyDirtyAndActionProperties();

        AppServices.Logs.Log(
            $"Sınav değerlendirmesi tamamlandı: {submission.StudentName} " +
            $"(Okul No: {submission.DisplayStudentNumber}, Sınav #{submission.ExamId}, Toplam Puan: {submission.Score:F1})");

        if (hadChanges)
        {
            ExportStatus = $"{submission.StudentName} için manuel puan/not değişiklikleri kaydedildi ve onaylandı (Toplam: {submission.Score:F1}).";
        }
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

        int totalQuestionCount = questionIds.Count;
        var weights = exam?.Weights ?? AppServices.Weights;

        int number = 1;
        foreach (var qId in questionIds)
        {
            var q = AppServices.Questions.GetById(qId);
            var a = submission.Answers.FirstOrDefault(x => x.QuestionId == qId);

            if (q == null)
            {
                double fallbackMax = Math.Round(ScoringService.ResolveQuestionMaxPoints(exam, qId, totalQuestionCount), 1);
                SelectedPaperItems.Add(new SubmissionQuestionItemViewModel(
                    autoPoints: 0,
                    maxPoints: fallbackMax,
                    initialManualScore: a?.ManualScore,
                    initialInstructorNote: a?.InstructorNote,
                    onChanged: OnPaperItemChanged)
                {
                    QuestionId = qId,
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

            if (q.Type == QuestionType.Classic)
            {
                string resolvedKey = SqliteQuestionRepository.ResolveEffectiveAnswerKey(q, a);
                if (!string.IsNullOrWhiteSpace(resolvedKey))
                    q.AnswerKey = resolvedKey;
            }

            var (earnedPoints, maxPoints) = AppServices.Scoring.CalculateQuestionScore(
                exam, q, a, totalQuestionCount, weights);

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

                SelectedPaperItems.Add(new SubmissionQuestionItemViewModel(
                    autoPoints: earnedPoints,
                    maxPoints: maxPoints,
                    initialManualScore: a?.ManualScore,
                    initialInstructorNote: a?.InstructorNote,
                    onChanged: OnPaperItemChanged)
                {
                    QuestionId = q.Id,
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
                string effectiveAnswerKey = SqliteQuestionRepository.ResolveEffectiveAnswerKey(q, a);
                bool isMissingAnswerKey = string.IsNullOrWhiteSpace(effectiveAnswerKey);

                double similarity = (isEmpty || isMissingAnswerKey)
                    ? 0.0
                    : ScoringService.CalculateClassicScoreStatic(studentText, effectiveAnswerKey);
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
                else if (isMissingAnswerKey)
                {
                    statusText = "⚠ Cevap Anahtarı Tanımlanmamış";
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

                SelectedPaperItems.Add(new SubmissionQuestionItemViewModel(
                    autoPoints: earnedPoints,
                    maxPoints: maxPoints,
                    initialManualScore: a?.ManualScore,
                    initialInstructorNote: a?.InstructorNote,
                    onChanged: OnPaperItemChanged)
                {
                    QuestionId = q.Id,
                    QuestionNumber = number++,
                    QuestionTypeBadge = "Klasik",
                    QuestionText = q.Text,
                    StudentAnswer = studentText,
                    CorrectAnswer = effectiveAnswerKey,
                    IsMissingAnswerKey = isMissingAnswerKey,
                    StatusText = statusText,
                    StatusBackground = bg,
                    StatusForeground = fg
                });
            }
            else if (q.Type == QuestionType.Coding)
            {
                bool isEmpty = a == null || ScoringService.IsBlankCodingAnswer(q, a.Code);
                string studentCode = !isEmpty
                    ? a!.Code.Trim()
                    : "Boş Bırakıldı";

                string evalSummary = "";
                if (!isEmpty && a?.Evaluation != null)
                {
                    var ev = a.Evaluation;
                    string complexityPart = $"Zaman: {ev.Complexity?.Time ?? "?"}, Bellek: {ev.Complexity?.Space ?? "?"}";
                    string memoryPart = ev.PeakMemory.HasValue
                        ? $", Tepe Bellek: {FormatMemory(ev.PeakMemory.Value)}"
                        : "";
                    evalSummary = ev.Compiled
                        ? $"{ev.CompilerOutput} (Geçen Test: {ev.PassedTests}/{ev.TotalTests}, {complexityPart}{memoryPart})"
                        : $"Derleme Hatası: {ev.CompilerOutput}";
                }

                string statusText;
                string statusBg;
                string statusFg;
                bool hasCompileError = !isEmpty &&
                                       (a?.Evaluation is { Compiled: false } ||
                                        (a?.Evaluation == null &&
                                         !string.IsNullOrWhiteSpace(evalSummary) &&
                                         evalSummary.Contains("Derleme Hatası", StringComparison.OrdinalIgnoreCase)));

                if (isEmpty)
                {
                    statusText = "Boş Bırakıldı";
                    statusBg = "#FFE2E8F0";
                    statusFg = "#FF475569";
                }
                else if (a?.Evaluation is { Compiled: true })
                {
                    statusText = "✓ Derlendi";
                    statusBg = "#FFDCFCE7";
                    statusFg = "#FF15803D";
                }
                else if (hasCompileError)
                {
                    statusText = "✗ Derleme Hatası";
                    statusBg = "#FFFEE2E2";
                    statusFg = "#FFB91C1C";
                }
                else
                {
                    statusText = "Kod Gönderildi";
                    statusBg = "#FFE8F4FD";
                    statusFg = "#FF0066CC";
                }

                SelectedPaperItems.Add(new SubmissionQuestionItemViewModel(
                    autoPoints: earnedPoints,
                    maxPoints: maxPoints,
                    initialManualScore: a?.ManualScore,
                    initialInstructorNote: a?.InstructorNote,
                    onChanged: OnPaperItemChanged)
                {
                    QuestionId = q.Id,
                    QuestionNumber = number++,
                    QuestionTypeBadge = "Kodlama",
                    QuestionText = q.Text,
                    StudentAnswer = studentCode,
                    CorrectAnswer = "",
                    IsCoding = true,
                    CompilerOutput = evalSummary,
                    StatusText = statusText,
                    StatusBackground = statusBg,
                    StatusForeground = statusFg
                });
            }
        }

        UpdateLivePaperSummary();
    }

    private void ExportFilteredSubmissionsToCsv()
    {
        if (Submissions.Count == 0)
        {
            ExportStatus = "Dışa aktarılacak sonuç kaydı bulunamadı.";
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Sınav Sonuçlarını CSV Olarak Dışa Aktar",
            Filter = "CSV Dosyası (*.csv)|*.csv",
            FileName = $"sinav_sonuclari_{DateTime.Now:yyyyMMdd_HHmm}.csv",
            DefaultExt = ".csv"
        };

        if (dlg.ShowDialog() != true)
            return;

        try
        {
            var headers = new[]
            {
                "Öğrenci Adı",
                "Öğrenci No",
                "Sınav ID",
                "Sınav Adı",
                "Puan",
                "Gönderim Tarihi",
                "Değerlendirme Durumu"
            };

            var rows = Submissions.Select(s => (IReadOnlyList<string>)new[]
            {
                s.StudentName,
                s.DisplayStudentNumber,
                s.ExamId.ToString(CultureInfo.InvariantCulture),
                string.IsNullOrWhiteSpace(s.ExamTitle) ? $"Sınav #{s.ExamId}" : s.ExamTitle,
                s.Score.ToString("F1", TurkishCulture),
                s.SubmittedAt.ToString("dd.MM.yyyy HH:mm:ss", TurkishCulture),
                s.IsEvaluated ? "Değerlendirildi" : "Beklemede"
            });

            CsvExporter.WriteCsv(dlg.FileName, headers, rows);
            AppServices.Logs.Log($"Sınav sonuçları CSV dışa aktarıldı: {Submissions.Count} kayıt -> {Path.GetFileName(dlg.FileName)}");
            ExportStatus = $"{Submissions.Count} sonuç CSV olarak dışa aktarıldı: {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            ExportStatus = $"CSV dışa aktarma hatası: {ex.Message}";
        }
    }

    private static string FormatMemory(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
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

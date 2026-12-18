using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Network;
using ProgLab.Services;
using ProgLab.Views.Instructor;

namespace ProgLab.ViewModels.Instructor;

public class SelectableQuestion : ObservableObject
{
    private bool _isSelected;
    private double _points = 10;

    public Question Question { get; }
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public double Points
    {
        get => _points;
        set
        {
            if (Set(ref _points, value))
                OnPropertyChanged(nameof(PointsText));
        }
    }

    public string TypeLabel => QuestionTypeToTurkishConverter.ToTurkish(Question.Type);

    public string TypeBadgeBackground => Question.Type switch
    {
        QuestionType.Classic => "#FEF3C7",
        QuestionType.Coding => "#DCFCE7",
        _ => "#DBEAFE"
    };

    public string TypeBadgeForeground => Question.Type switch
    {
        QuestionType.Classic => "#B45309",
        QuestionType.Coding => "#15803D",
        _ => "#1D4ED8"
    };

    public string ShortTitle
    {
        get
        {
            string raw = (Question.Text ?? "").Replace("\r\n", " ").Replace("\n", " ").Trim();
            while (raw.Contains("  ", StringComparison.Ordinal))
                raw = raw.Replace("  ", " ", StringComparison.Ordinal);
            return raw.Length > 85 ? raw[..82] + "..." : raw;
        }
    }

    public string PointsText => $"{Points:0.#} Puan";

    public SelectableQuestion(Question q, bool isSelected = false, double points = 10)
    {
        Question = q;
        _isSelected = isSelected;
        _points = points;
    }
}

/// <summary>
/// Eğitmenin sınav oluşturma, düzenleme, ağ üzerinden yayınlama/başlatma
/// ve bağlı öğrencileri anlık izleme işlemlerini yöneten ViewModel.
/// </summary>
public class ExamManagerViewModel : ObservableObject, IDisposable
{
    public const string AllTypesLabel = "Tümü";

    public ObservableCollection<Exam> Exams { get; } = new();
    public ObservableCollection<SelectableQuestion> Choices { get; } = new();
    public ObservableCollection<SelectableQuestion> FilteredChoices { get; } = new();
    public ObservableCollection<SelectableQuestion> SelectedChoices { get; } = new();
    public ObservableCollection<ConnectedStudentInfo> ConnectedStudents { get; } = new();
    public string[] QuestionFilterTypes { get; } = { AllTypesLabel, "Kodlama", "Klasik", "Çoktan Seçmeli" };

    private string _selectedQuestionFilterType = AllTypesLabel;
    public string SelectedQuestionFilterType
    {
        get => _selectedQuestionFilterType;
        set
        {
            if (Set(ref _selectedQuestionFilterType, value))
                ApplyQuestionFilter();
        }
    }

    private string _questionSearchText = "";
    public string QuestionSearchText
    {
        get => _questionSearchText;
        set
        {
            if (Set(ref _questionSearchText, value))
                ApplyQuestionFilter();
        }
    }

    public bool IsServerRunning => AppServices.TcpServer.IsRunning;
    public string NetworkStatusText => IsServerRunning ? "Yerel Ağ Yayını Aktif" : "Ağ Yayını Kapalı";
    public string NetworkStatusColor => IsServerRunning ? "#15803D" : "#DC2626";
    public string ConnectedClientsText => $"{AppServices.TcpServer.ClientCount} Öğrenci Bağlı";

    public int ConnectedStudentCount => ConnectedStudents.Count;
    public bool HasConnectedStudents => ConnectedStudents.Count > 0;
    public bool HasNoConnectedStudents => ConnectedStudents.Count == 0;

    private bool _isStudentsPanelOpen;
    public bool IsStudentsPanelOpen
    {
        get => _isStudentsPanelOpen;
        set
        {
            if (Set(ref _isStudentsPanelOpen, value))
            {
                OnPropertyChanged(nameof(ToggleStudentsButtonText));
            }
        }
    }

    public string ToggleStudentsButtonText => IsStudentsPanelOpen ? "Öğrencileri Gizle ✕" : "Öğrencileri Göster ▸";

    private string _newTitle = "";
    public string NewTitle { get => _newTitle; set => Set(ref _newTitle, value); }

    private DateTime? _newExamDate = DateTime.Today;
    public DateTime? NewExamDate
    {
        get => _newExamDate;
        set => Set(ref _newExamDate, value);
    }

    private string _newStartTime = DateTime.Now.ToString("HH:mm");
    public string NewStartTime
    {
        get => _newStartTime;
        set
        {
            if (Set(ref _newStartTime, value))
                RecalculateDurationFromTimes();
        }
    }

    private string _newEndTime = DateTime.Now.AddMinutes(30).ToString("HH:mm");
    public string NewEndTime
    {
        get => _newEndTime;
        set
        {
            if (Set(ref _newEndTime, value))
                RecalculateDurationFromTimes();
        }
    }

    private int _newDuration = 30;
    public int NewDuration { get => _newDuration; set => Set(ref _newDuration, value); }

    private bool _isInstructorStarted = true;
    public bool IsInstructorStarted
    {
        get => _isInstructorStarted;
        set
        {
            if (Set(ref _isInstructorStarted, value))
                OnPropertyChanged(nameof(IsStudentStarted));
        }
    }

    public bool IsStudentStarted
    {
        get => !_isInstructorStarted;
        set
        {
            if (IsInstructorStarted == value)
                IsInstructorStarted = !value;
        }
    }

    private bool _autoSubmitOnTimeout = true;
    public bool AutoSubmitOnTimeout
    {
        get => _autoSubmitOnTimeout;
        set => Set(ref _autoSubmitOnTimeout, value);
    }

    private bool _autoEvaluateOnSubmit = true;
    public bool AutoEvaluateOnSubmit
    {
        get => _autoEvaluateOnSubmit;
        set => Set(ref _autoEvaluateOnSubmit, value);
    }

    private Exam? _selected;
    public Exam? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelectedExam));
                RefreshAttendance();
            }
        }
    }

    public bool HasSelectedExam => Selected != null;

    /// <summary>Seçili sınavın yoklaması: sınav sırasında bağlanan öğrenciler ve teslim durumları.</summary>
    public ObservableCollection<AttendanceRow> Attendance { get; } = new();
    public bool HasAttendance => Attendance.Count > 0;

    private string _attendanceHeader = "";
    public string AttendanceHeader { get => _attendanceHeader; private set => Set(ref _attendanceHeader, value); }

    private void RefreshAttendance()
    {
        Attendance.Clear();
        if (Selected is { } exam)
        {
            bool ended = !AppServices.TcpServer.IsExamRunning(exam.Id);
            foreach (var a in SqliteAttendanceRepository.GetByExam(exam.Id)
                         .OrderBy(a => a.HasSubmitted).ThenBy(a => a.FullName, StringComparer.CurrentCulture))
                Attendance.Add(new AttendanceRow(a, ended));

            int submitted = Attendance.Count(r => r.Source.HasSubmitted);
            AttendanceHeader = Attendance.Count == 0
                ? $"'{exam.Title}' sınavı sırasında henüz bağlanan öğrenci yok."
                : $"'{exam.Title}': {Attendance.Count} öğrenci bağlandı, {submitted} teslim etti.";
        }
        else
        {
            AttendanceHeader = "Katılımı görmek için soldan bir sınav seçin.";
        }
        OnPropertyChanged(nameof(HasAttendance));
    }

    private bool _isEditMode;
    public bool IsEditMode
    {
        get => _isEditMode;
        set
        {
            if (Set(ref _isEditMode, value))
            {
                OnPropertyChanged(nameof(FormTitle));
                OnPropertyChanged(nameof(SaveButtonText));
            }
        }
    }

    public string FormTitle => IsEditMode ? "Sınavı Düzenle" : "Yeni Sınav Oluştur";
    public string SaveButtonText => IsEditMode ? "Sınavı Güncelle" : "Sınavı Oluştur";

    private int _editingExamId;

    private double _weightTestsPercent = 70;
    public double WeightTestsPercent
    {
        get => _weightTestsPercent;
        set
        {
            if (Set(ref _weightTestsPercent, value))
            {
                OnPropertyChanged(nameof(WeightsTotalPercent));
                OnPropertyChanged(nameof(WeightsTotalSummary));
            }
        }
    }

    private double _weightTimePercent = 20;
    public double WeightTimePercent
    {
        get => _weightTimePercent;
        set
        {
            if (Set(ref _weightTimePercent, value))
            {
                OnPropertyChanged(nameof(WeightsTotalPercent));
                OnPropertyChanged(nameof(WeightsTotalSummary));
            }
        }
    }

    private double _weightSpacePercent = 10;
    public double WeightSpacePercent
    {
        get => _weightSpacePercent;
        set
        {
            if (Set(ref _weightSpacePercent, value))
            {
                OnPropertyChanged(nameof(WeightsTotalPercent));
                OnPropertyChanged(nameof(WeightsTotalSummary));
            }
        }
    }

    public double WeightsTotalPercent => Math.Round(WeightTestsPercent + WeightTimePercent + WeightSpacePercent, 1);
    public string WeightsTotalSummary => $"Toplam: %{WeightsTotalPercent:0.#}";

    public int SelectedQuestionCount => Choices.Count(c => c.IsSelected);
    public bool HasSelectedQuestions => SelectedQuestionCount > 0;
    public bool HasNoSelectedQuestions => SelectedQuestionCount == 0;
    public double TotalSelectedPoints => Math.Round(Choices.Where(c => c.IsSelected).Sum(c => c.Points), 1);
    public string SelectedCountSummary => $"Seçilen: {SelectedQuestionCount}/{Choices.Count} ({TotalSelectedPoints:0.#} Puan)";

    public string OpenQuestionPickerButtonText => SelectedQuestionCount > 0
        ? $"🔍 Soru Seç / Düzenle ({SelectedQuestionCount} Soru)"
        : "🔍 Soru Seç / Düzenle";

    public int SelectedMcCount => Choices.Count(c => c.IsSelected && c.Question.Type == QuestionType.MultipleChoice);
    public int SelectedCodingCount => Choices.Count(c => c.IsSelected && c.Question.Type == QuestionType.Coding);
    public int SelectedClassicCount => Choices.Count(c => c.IsSelected && c.Question.Type == QuestionType.Classic);
    public bool HasSelectedMc => SelectedMcCount > 0;
    public bool HasSelectedCoding => SelectedCodingCount > 0;
    public bool HasSelectedClassic => SelectedClassicCount > 0;

    public string TotalPointsBadgeText
    {
        get
        {
            if (SelectedQuestionCount == 0) return "Toplam: 0 / 100 Puan";
            if (Math.Abs(TotalSelectedPoints - 100.0) < 0.05) return "✓ Toplam: 100 / 100 Puan";
            return TotalSelectedPoints < 100.0
                ? $"⚠ Toplam: {TotalSelectedPoints:0.#} / 100 Puan (Eksik)"
                : $"⚠ Toplam: {TotalSelectedPoints:0.#} / 100 Puan (Fazla)";
        }
    }

    public string TotalPointsBadgeBackground
    {
        get
        {
            if (SelectedQuestionCount == 0) return "#E2E8F0";
            if (Math.Abs(TotalSelectedPoints - 100.0) < 0.05) return "#DCFCE7";
            return TotalSelectedPoints < 100.0 ? "#FEF3C7" : "#FEE2E2";
        }
    }

    public string TotalPointsBadgeBorder
    {
        get
        {
            if (SelectedQuestionCount == 0) return "#CBD5E1";
            if (Math.Abs(TotalSelectedPoints - 100.0) < 0.05) return "#86EFAC";
            return TotalSelectedPoints < 100.0 ? "#FCD34D" : "#FCA5A5";
        }
    }

    public string TotalPointsBadgeForeground
    {
        get
        {
            if (SelectedQuestionCount == 0) return "#475569";
            if (Math.Abs(TotalSelectedPoints - 100.0) < 0.05) return "#15803D";
            return TotalSelectedPoints < 100.0 ? "#B45309" : "#B91C1C";
        }
    }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _isErrorStatus;
    public bool IsErrorStatus { get => _isErrorStatus; set => Set(ref _isErrorStatus, value); }

    public ICommand SaveCommand { get; }
    public ICommand EditSelectedCommand { get; }
    public ICommand CancelEditCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand BroadcastCommand { get; }
    public ICommand StartExamCommand { get; }
    public ICommand EndExamCommand { get; }
    public ICommand AddExtraTimeCommand { get; }
    public ICommand OpenQuestionPickerCommand { get; }
    public ICommand RemoveSelectedQuestionCommand { get; }
    public ICommand SelectAllQuestionsCommand { get; }
    public ICommand DeselectAllQuestionsCommand { get; }
    public ICommand DistributeEqualPointsCommand { get; }
    public ICommand ToggleStudentsPanelCommand { get; }

    private bool _isBulkUpdatingSelection;
    private bool _disposed;

    public ExamManagerViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Sınav Yöneticisine erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        SaveCommand = new RelayCommand(SaveExam);
        EditSelectedCommand = new RelayCommand(LoadSelectedForEdit);
        CancelEditCommand = new RelayCommand(CancelEdit);
        DeleteCommand = new RelayCommand(Delete);
        BroadcastCommand = new RelayCommand(async () => await PublishExamAsync());
        StartExamCommand = new RelayCommand(async () => await StartExamAsync());
        EndExamCommand = new RelayCommand(async () => await EndExamAsync());
        AddExtraTimeCommand = new RelayCommand(async p => await AddExtraTimeAsync(p as Exam));
        OpenQuestionPickerCommand = new RelayCommand(OpenQuestionPicker);
        RemoveSelectedQuestionCommand = new RelayCommand(p => RemoveSelectedQuestion(p as SelectableQuestion));
        SelectAllQuestionsCommand = new RelayCommand(() => ToggleAllQuestions(true));
        DeselectAllQuestionsCommand = new RelayCommand(() => ToggleAllQuestions(false));
        DistributeEqualPointsCommand = new RelayCommand(DistributeEqualPoints);
        ToggleStudentsPanelCommand = new RelayCommand(() => IsStudentsPanelOpen = !IsStudentsPanelOpen);

        ReloadQuestions();
        Reload();
        RefreshConnectedStudents();

        // TCP dinleyiciyi ve UDP otomatik keşfi başlat; bağlı öğrencileri canlı takip et
        AppServices.TcpServer.ClientCountChanged += OnClientCountChanged;
        AppServices.TcpServer.ConnectedStudentsChanged += OnConnectedStudentsChanged;
        AppServices.SubmissionsChanged += OnSubmissionReceived;
        AppServices.TcpServer.ServerStateChanged += OnServerStateChanged;
        AppServices.TcpServer.ExamAutoEnded += OnExamAutoEnded;

        _ = EnsureServerStartedAsync();
    }

    private async Task EnsureServerStartedAsync()
    {
        try
        {
            await AppServices.Server.StartAsync(AppServices.DefaultPort);
            Application.Current?.Dispatcher?.InvokeAsync(NotifyNetworkStatusChanged);
        }
        catch (Exception ex)
        {
            Application.Current?.Dispatcher?.InvokeAsync(() =>
            {
                NotifyNetworkStatusChanged();
                SetStatus($"Ağ sunucusu başlatılamadı: {ex.Message}", true);
            });
        }
    }

    private void OnClientCountChanged(int _) =>
        Application.Current?.Dispatcher?.InvokeAsync(RefreshConnectedStudents);

    private void OnConnectedStudentsChanged() =>
        Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            RefreshConnectedStudents();
            RefreshAttendance();
            RefreshAttendanceSummaries();
        });

    private void OnSubmissionReceived(Submission _) =>
        Application.Current?.Dispatcher?.InvokeAsync(() => Reload());

    private void OnServerStateChanged(bool _) =>
        Application.Current?.Dispatcher?.InvokeAsync(NotifyNetworkStatusChanged);

    private void OnExamAutoEnded(int examId, string reason)
    {
        Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            var exam = Exams.FirstOrDefault(e => e.Id == examId);
            if (exam != null)
            {
                exam.IsStarted = false;
                try { AppServices.Exams.Update(exam); } catch { }
            }
            Reload();
            SetStatus($"Sınav #{examId} süresi dolduğu için sunucu tarafından otomatik sonlandırıldı.", false);
        });
    }

    private void NotifyNetworkStatusChanged()
    {
        OnPropertyChanged(nameof(IsServerRunning));
        OnPropertyChanged(nameof(NetworkStatusText));
        OnPropertyChanged(nameof(NetworkStatusColor));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        AppServices.TcpServer.ClientCountChanged -= OnClientCountChanged;
        AppServices.TcpServer.ConnectedStudentsChanged -= OnConnectedStudentsChanged;
        AppServices.SubmissionsChanged -= OnSubmissionReceived;
        AppServices.TcpServer.ServerStateChanged -= OnServerStateChanged;
        AppServices.TcpServer.ExamAutoEnded -= OnExamAutoEnded;
    }

    private void RefreshConnectedStudents()
    {
        var snapshot = AppServices.TcpServer.GetConnectedStudents();
        ConnectedStudents.Clear();
        foreach (var student in snapshot)
        {
            ConnectedStudents.Add(student);
        }

        OnPropertyChanged(nameof(ConnectedClientsText));
        OnPropertyChanged(nameof(ConnectedStudentCount));
        OnPropertyChanged(nameof(HasConnectedStudents));
        OnPropertyChanged(nameof(HasNoConnectedStudents));
    }

    private void RecalculateDurationFromTimes()
    {
        if (TimeSpan.TryParse(NewStartTime?.Trim(), out var startTs) &&
            TimeSpan.TryParse(NewEndTime?.Trim(), out var endTs))
        {
            var diff = endTs - startTs;
            if (diff.TotalMinutes > 0)
            {
                NewDuration = (int)Math.Round(diff.TotalMinutes);
            }
        }
    }

    private void ReloadQuestions(bool preserveSelection = false)
    {
        var previousSelection = preserveSelection
            ? Choices.ToDictionary(c => c.Question.Id, c => (c.IsSelected, c.Points))
            : new Dictionary<int, (bool IsSelected, double Points)>();

        _isBulkUpdatingSelection = true;
        try
        {
            Choices.Clear();
            foreach (var q in AppServices.Questions.GetAll())
            {
                bool isSelected = previousSelection.TryGetValue(q.Id, out var prev) && prev.IsSelected;
                double points = previousSelection.TryGetValue(q.Id, out prev) ? prev.Points : 10;

                var selectable = new SelectableQuestion(q, isSelected, points);
                selectable.PropertyChanged += (_, e) =>
                {
                    if (!_isBulkUpdatingSelection &&
                        e.PropertyName is nameof(SelectableQuestion.IsSelected) or nameof(SelectableQuestion.Points))
                    {
                        RefreshSelectionSummary(rebuildSelectedList: e.PropertyName == nameof(SelectableQuestion.IsSelected));
                    }
                };
                Choices.Add(selectable);
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        ApplyQuestionFilter();
        RefreshSelectionSummary(rebuildSelectedList: true);
    }

    private void RefreshSelectionSummary(bool rebuildSelectedList)
    {
        if (rebuildSelectedList)
        {
            SelectedChoices.Clear();
            foreach (var c in Choices.Where(x => x.IsSelected))
                SelectedChoices.Add(c);
        }

        OnPropertyChanged(nameof(SelectedQuestionCount));
        OnPropertyChanged(nameof(HasSelectedQuestions));
        OnPropertyChanged(nameof(HasNoSelectedQuestions));
        OnPropertyChanged(nameof(TotalSelectedPoints));
        OnPropertyChanged(nameof(SelectedCountSummary));
        OnPropertyChanged(nameof(OpenQuestionPickerButtonText));
        OnPropertyChanged(nameof(SelectedMcCount));
        OnPropertyChanged(nameof(SelectedCodingCount));
        OnPropertyChanged(nameof(SelectedClassicCount));
        OnPropertyChanged(nameof(HasSelectedMc));
        OnPropertyChanged(nameof(HasSelectedCoding));
        OnPropertyChanged(nameof(HasSelectedClassic));
        OnPropertyChanged(nameof(TotalPointsBadgeText));
        OnPropertyChanged(nameof(TotalPointsBadgeBackground));
        OnPropertyChanged(nameof(TotalPointsBadgeBorder));
        OnPropertyChanged(nameof(TotalPointsBadgeForeground));
    }

    private void OpenQuestionPicker()
    {
        // Soru bankasında yeni eklenmiş sorular varsa mevcut seçimleri koruyarak güncelle
        ReloadQuestions(preserveSelection: true);

        var pickerVm = new QuestionPickerViewModel(Choices);
        var dialog = new QuestionPickerDialog(pickerVm);
        if (Application.Current?.MainWindow != null)
            dialog.Owner = Application.Current.MainWindow;

        if (dialog.ShowDialog() != true)
            return;

        var pickedById = pickerVm.AllItems.ToDictionary(i => i.Question.Id);
        _isBulkUpdatingSelection = true;
        try
        {
            foreach (var choice in Choices)
            {
                if (pickedById.TryGetValue(choice.Question.Id, out var picked))
                {
                    choice.IsSelected = picked.IsSelected;
                    choice.Points = picked.Points;
                }
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        RefreshSelectionSummary(rebuildSelectedList: true);
        SetStatus($"Soru seçimi güncellendi: {SelectedQuestionCount} soru, toplam {TotalSelectedPoints:0.#} puan.", false);
    }

    private void RemoveSelectedQuestion(SelectableQuestion? item)
    {
        if (item == null) return;
        item.IsSelected = false;
    }

    private void ApplyQuestionFilter()
    {
        IEnumerable<SelectableQuestion> query = Choices;

        var targetType = QuestionTypeToTurkishConverter.FromTurkishFilter(SelectedQuestionFilterType);
        if (targetType.HasValue)
        {
            query = query.Where(c => c.Question.Type == targetType.Value);
        }

        if (!string.IsNullOrWhiteSpace(QuestionSearchText))
        {
            var search = QuestionSearchText.Trim();
            query = query.Where(c =>
                c.Question.Text.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                c.Question.Category.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                QuestionTypeToTurkishConverter.ToTurkish(c.Question.Type).Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        FilteredChoices.Clear();
        foreach (var item in query)
            FilteredChoices.Add(item);
    }

    private void Reload(int? selectId = null)
    {
        int? targetId = selectId ?? Selected?.Id;
        var submissionCounts = AppServices.Submissions.GetAll()
            .GroupBy(s => s.ExamId)
            .ToDictionary(g => g.Key, g => g.Count());

        Exams.Clear();
        foreach (var e in AppServices.Exams.GetAll())
        {
            e.SubmittedStudentCount = submissionCounts.TryGetValue(e.Id, out int count) ? count : 0;
            Exams.Add(e);
        }
        RefreshAttendanceSummaries();

        if (targetId.HasValue)
            Selected = Exams.FirstOrDefault(x => x.Id == targetId.Value);
        RefreshAttendance();
    }

    /// <summary>Sınav kartlarındaki "Sınavda / Göndermedi" sayıları.</summary>
    private void RefreshAttendanceSummaries()
    {
        foreach (var e in Exams)
        {
            bool ended = !AppServices.TcpServer.IsExamRunning(e.Id);
            var open = SqliteAttendanceRepository.GetByExam(e.Id).Where(a => a.Status is ExamAttendance.InExam or ExamAttendance.Disconnected).ToList();
            e.AttendanceSummary = open.Count == 0 ? "" : ended ? $"Göndermedi: {open.Count}" : $"Sınavda: {open.Count}";
        }
    }

    private void ToggleAllQuestions(bool select)
    {
        var target = select ? FilteredChoices : Choices;
        foreach (var c in target)
            c.IsSelected = select;
    }

    private void DistributeEqualPoints()
    {
        var selected = Choices.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
        {
            SetStatus("Eşit puanlamak için önce en az bir soru seçin.", true);
            return;
        }

        int count = selected.Count;
        _isBulkUpdatingSelection = true;
        try
        {
            if (count <= 100)
            {
                int basePoints = 100 / count;
                int remainder = 100 % count;
                for (int i = 0; i < count; i++)
                    selected[i].Points = basePoints + (i < remainder ? 1 : 0);
            }
            else
            {
                int baseTenths = 1000 / count;
                int remTenths = 1000 % count;
                for (int i = 0; i < count; i++)
                    selected[i].Points = Math.Round((baseTenths + (i < remTenths ? 1 : 0)) / 10.0, 1);
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }

        RefreshSelectionSummary(rebuildSelectedList: false);
        SetStatus($"Seçili {count} soruya toplam 100 puan eşit dağıtıldı.", false);
    }

    private void LoadSelectedForEdit()
    {
        if (Selected == null) return;

        IsEditMode = true;
        _editingExamId = Selected.Id;

        NewTitle = Selected.Title;
        NewExamDate = (!string.IsNullOrWhiteSpace(Selected.ExamDate) &&
                       (DateTime.TryParseExact(Selected.ExamDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate) ||
                        DateTime.TryParse(Selected.ExamDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedDate)))
            ? parsedDate.Date
            : DateTime.Today;
        NewStartTime = string.IsNullOrWhiteSpace(Selected.StartTime)
            ? DateTime.Now.ToString("HH:mm")
            : Selected.StartTime;
        NewEndTime = string.IsNullOrWhiteSpace(Selected.EndTime)
            ? DateTime.Now.AddMinutes(Selected.DurationMinutes).ToString("HH:mm")
            : Selected.EndTime;
        NewDuration = Selected.DurationMinutes;
        IsInstructorStarted = Selected.IsInstructorStarted;
        AutoSubmitOnTimeout = Selected.AutoSubmitOnTimeout;
        AutoEvaluateOnSubmit = Selected.AutoEvaluateOnSubmit;
        WeightTestsPercent = Math.Round((Selected.Weights?.TestCases ?? 0.70) * 100, 1);
        WeightTimePercent = Math.Round((Selected.Weights?.TimeComplexity ?? 0.20) * 100, 1);
        WeightSpacePercent = Math.Round((Selected.Weights?.SpaceComplexity ?? 0.10) * 100, 1);

        var questionIdSet = new HashSet<int>(Selected.QuestionIds);
        _isBulkUpdatingSelection = true;
        try
        {
            foreach (var choice in Choices)
            {
                choice.IsSelected = questionIdSet.Contains(choice.Question.Id);
                choice.Points = (Selected.QuestionPoints != null &&
                                 Selected.QuestionPoints.TryGetValue(choice.Question.Id, out var pts) &&
                                 pts > 0)
                    ? pts
                    : 10;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }
        RefreshSelectionSummary(rebuildSelectedList: true);

        SetStatus($"Sınav #{_editingExamId} ('{Selected.Title}') düzenleme moduna alındı.", false);
    }

    private void CancelEdit()
    {
        ResetFormDefaults();
        SetStatus("Sınav düzenleme iptal edildi.", false);
    }

    private void ResetFormDefaults()
    {
        IsEditMode = false;
        _editingExamId = 0;
        NewTitle = "";
        NewExamDate = DateTime.Today;
        NewStartTime = DateTime.Now.ToString("HH:mm");
        NewEndTime = DateTime.Now.AddMinutes(30).ToString("HH:mm");
        NewDuration = 30;
        IsInstructorStarted = true;
        AutoSubmitOnTimeout = true;
        AutoEvaluateOnSubmit = true;
        WeightTestsPercent = 70;
        WeightTimePercent = 20;
        WeightSpacePercent = 10;
        _isBulkUpdatingSelection = true;
        try
        {
            foreach (var c in Choices)
            {
                c.IsSelected = false;
                c.Points = 10;
            }
        }
        finally
        {
            _isBulkUpdatingSelection = false;
        }
        RefreshSelectionSummary(rebuildSelectedList: true);
    }

    private void SaveExam()
    {
        SetStatus("", false);

        var selectedChoices = Choices.Where(c => c.IsSelected).ToList();
        var ids = selectedChoices.Select(c => c.Question.Id).ToList();
        if (string.IsNullOrWhiteSpace(NewTitle))
        {
            SetStatus("Lütfen sınav başlığını girin.", true);
            return;
        }

        if (!NewExamDate.HasValue)
        {
            SetStatus("Lütfen sınav tarihini seçin.", true);
            return;
        }

        if (!TimeSpan.TryParse(NewStartTime?.Trim(), out var startTs))
        {
            SetStatus("Başlangıç saatini SS:DD formatında girin (Örn: 14:00).", true);
            return;
        }

        if (!TimeSpan.TryParse(NewEndTime?.Trim(), out var endTs))
        {
            SetStatus("Bitiş saatini SS:DD formatında girin (Örn: 14:30).", true);
            return;
        }

        var diffMinutes = (int)Math.Round((endTs - startTs).TotalMinutes);
        if (diffMinutes <= 0)
        {
            SetStatus("Bitiş saati başlangıç saatinden sonra olmalıdır.", true);
            return;
        }

        NewDuration = diffMinutes;

        if (ids.Count == 0)
        {
            SetStatus("Lütfen sınav için en az bir soru seçin.", true);
            return;
        }

        if (selectedChoices.Any(c => c.Points <= 0))
        {
            SetStatus("Seçilen tüm soruların puanı 0'dan büyük olmalıdır.", true);
            return;
        }

        if (WeightTestsPercent < 0 || WeightTimePercent < 0 || WeightSpacePercent < 0 ||
            Math.Abs(WeightsTotalPercent - 100.0) > 0.1)
        {
            SetStatus("Kodlama puan ağırlıkları negatif olamaz ve toplamı %100 olmalıdır.", true);
            return;
        }

        try
        {
            var existingExam = IsEditMode ? Exams.FirstOrDefault(x => x.Id == _editingExamId) : null;
            string examDate = NewExamDate.Value.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var exam = new Exam
            {
                Id = IsEditMode ? _editingExamId : 0,
                Title = NewTitle.Trim(),
                DurationMinutes = NewDuration,
                CreatedBy = existingExam?.CreatedBy ?? AppServices.CurrentUser?.Id,
                ExamDate = examDate,
                StartTime = startTs.ToString(@"hh\:mm"),
                EndTime = endTs.ToString(@"hh\:mm"),
                IsInstructorStarted = IsInstructorStarted,
                AutoSubmitOnTimeout = AutoSubmitOnTimeout,
                AutoEvaluateOnSubmit = AutoEvaluateOnSubmit,
                IsPublished = existingExam?.IsPublished ?? false,
                IsStarted = existingExam?.IsStarted ?? false,
                QuestionIds = ids,
                QuestionPoints = selectedChoices.ToDictionary(c => c.Question.Id, c => Math.Round(c.Points, 2)),
                Weights = new ScoreWeights
                {
                    TestCases = Math.Round(WeightTestsPercent / 100.0, 4),
                    TimeComplexity = Math.Round(WeightTimePercent / 100.0, 4),
                    SpaceComplexity = Math.Round(WeightSpacePercent / 100.0, 4)
                }
            };

            if (IsEditMode)
            {
                AppServices.Exams.Update(exam);
                AppServices.Logs.Log($"Sınav güncellendi: [ID: {exam.Id}] '{exam.Title}' ({exam.StartTime}-{exam.EndTime}, {exam.DurationMinutes} dk, {exam.StartModeText}, {exam.WeightsSummaryText})");
                SetStatus($"'{exam.Title}' sınavı başarıyla güncellendi.", false);
            }
            else
            {
                AppServices.Exams.Add(exam);
                AppServices.Logs.Log($"Sınav oluşturuldu: [ID: {exam.Id}] '{exam.Title}' ({exam.StartTime}-{exam.EndTime}, {exam.DurationMinutes} dk, {exam.StartModeText}, {exam.WeightsSummaryText})");
                SetStatus($"'{exam.Title}' sınavı başarıyla oluşturuldu.", false);
            }

            ResetFormDefaults();
            Reload(exam.Id);
        }
        catch (Exception ex)
        {
            SetStatus($"Sınav kaydedilirken hata: {ex.Message}", true);
        }
    }

    private void Delete()
    {
        if (Selected == null)
        {
            SetStatus("Önce silmek istediğiniz sınavı seçin.", true);
            return;
        }

        var examToDelete = Selected;

        var result = MessageBox.Show(
            $"'{examToDelete.Title}' adlı sınav silinecektir.\n\nDikkat: Bu sınava ait öğrenci gönderimleri de silinecektir.\nOnaylıyor musunuz?",
            "Sınav Silme Onayı",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            AppServices.Exams.Delete(examToDelete.Id);
            AppServices.Logs.Log($"Sınav silindi: [ID: {examToDelete.Id}] '{examToDelete.Title}'");

            if (IsEditMode && _editingExamId == examToDelete.Id)
                CancelEdit();

            Reload();
            SetStatus("Sınav başarıyla silindi.", false);
        }
        catch (Exception ex)
        {
            SetStatus($"Sınav silinirken hata: {ex.Message}", true);
        }
    }

    private async Task PublishExamAsync()
    {
        if (Selected == null)
        {
            SetStatus("Önce yayınlamak istediğiniz sınavı seçin.", true);
            return;
        }

        try
        {
            var exam = Selected;
            if (string.IsNullOrWhiteSpace(exam.ExamDate))
            {
                exam.ExamDate = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            if (string.IsNullOrWhiteSpace(exam.StartTime) || string.IsNullOrWhiteSpace(exam.EndTime))
            {
                var now = DateTime.Now;
                exam.StartTime = now.ToString("HH:mm");
                exam.EndTime = now.AddMinutes(Math.Max(1, exam.DurationMinutes)).ToString("HH:mm");
            }

            exam.IsPublished = true;
            exam.Questions = exam.QuestionIds.Select(id => AppServices.Questions.GetById(id)).Where(q => q != null).ToList()!;
            AppServices.Exams.Update(exam);

            // TCP sunucuyu garantiye alıp tüm öğrencilere aynı anda gönder
            await AppServices.Server.StartAsync(AppServices.DefaultPort);
            await AppServices.Server.BroadcastExamAsync(exam);

            AppServices.Logs.Log($"Sınav yayınlandı: [ID: {exam.Id}] '{exam.Title}' ({exam.StartTime}-{exam.EndTime}, {exam.StartModeText})");
            Reload(exam.Id);
            SetStatus($"'{exam.Title}' sınavı yayınlandı ve öğrencilerin ekranına gönderildi.", false);
            MessageBox.Show(
                $"'{exam.Title}' sınavı öğrencilerin ekranına yayınlandı.\nBaşlatma Türü: {exam.StartModeText}",
                "Sınav Yayınlandı",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SetStatus($"Sınav yayınlanırken hata: {ex.Message}", true);
        }
    }

    private async Task StartExamAsync()
    {
        if (Selected == null)
        {
            SetStatus("Önce başlatmak istediğiniz sınavı seçin.", true);
            return;
        }

        try
        {
            var exam = Selected;
            if (string.IsNullOrWhiteSpace(exam.ExamDate))
            {
                exam.ExamDate = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            if (string.IsNullOrWhiteSpace(exam.StartTime) || string.IsNullOrWhiteSpace(exam.EndTime))
            {
                var now = DateTime.Now;
                exam.StartTime = now.ToString("HH:mm");
                exam.EndTime = now.AddMinutes(Math.Max(1, exam.DurationMinutes)).ToString("HH:mm");
            }

            exam.IsPublished = true;
            exam.IsStarted = true;
            exam.Questions = exam.QuestionIds.Select(id => AppServices.Questions.GetById(id)).Where(q => q != null).ToList()!;
            AppServices.Exams.Update(exam);

            // TCP sunucuyu garantiye alıp tüm öğrencilere başlatma bilgisini ve sunucu süresini eş zamanlı yayınla
            await AppServices.Server.StartAsync(AppServices.DefaultPort);
            await AppServices.Server.BroadcastExamAsync(exam);

            AppServices.Logs.Log($"Sınav eğitmen tarafından başlatıldı: [ID: {exam.Id}] '{exam.Title}'");
            Reload(exam.Id);
            SetStatus($"'{exam.Title}' sınavı başlatıldı ve tüm öğrencilere eş zamanlı dağıtıldı!", false);
            MessageBox.Show(
                $"'{exam.Title}' sınavı başlatıldı. Öğrencilerin ekranında sınav aktifleşti ve sayaçlar sunucuyla senkronize edildi.",
                "Sınav Başlatıldı",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SetStatus($"Sınav başlatılırken hata: {ex.Message}", true);
        }
    }

    private async Task EndExamAsync()
    {
        if (Selected == null)
        {
            SetStatus("Önce sonlandırmak istediğiniz sınavı seçin.", true);
            return;
        }

        var exam = Selected;
        var confirm = MessageBox.Show(
            $"'{exam.Title}' sınavı şimdi sonlandırılacaktır.\n\n" +
            "Bağlı tüm öğrencilerin ekranlarında sınav otomatik teslim edilecek ve sonrasında geç gönderimler sunucu tarafından reddedilecektir.\n" +
            "Devam etmek istiyor musunuz?",
            "Sınavı Bitir",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            exam.IsStarted = false;
            exam.ExamDate = DateTime.Today.ToString("yyyy-MM-dd");
            exam.EndTime = DateTime.Now.ToString("HH:mm");
            AppServices.Exams.Update(exam);

            await AppServices.Server.EndExamAsync(exam.Id, "Sınav eğitmen tarafından sonlandırıldı.");

            AppServices.Logs.Log($"Sınav eğitmen tarafından sonlandırıldı: [ID: {exam.Id}] '{exam.Title}'");
            Reload(exam.Id);
            SetStatus($"'{exam.Title}' sınavı sonlandırıldı; öğrencilere otomatik teslim komutu gönderildi.", false);
        }
        catch (Exception ex)
        {
            SetStatus($"Sınav sonlandırılırken hata: {ex.Message}", true);
        }
    }

    private async Task AddExtraTimeAsync(Exam? parameterExam = null)
    {
        var exam = parameterExam ?? Selected;
        if (exam == null)
        {
            SetStatus("Ek süre eklemek için önce bir sınav seçin.", true);
            return;
        }

        Selected = exam;

        var dialog = new ExtraTimeDialog(exam);
        if (Application.Current?.MainWindow != null)
            dialog.Owner = Application.Current.MainWindow;

        if (dialog.ShowDialog() != true || dialog.AddedMinutes <= 0)
            return;

        int extraMinutes = dialog.AddedMinutes;

        try
        {
            var now = DateTime.Now;
            var (newExamDate, newEndTime, newDuration) = ExtraTimeDialog.CalculateExtendedSchedule(exam, extraMinutes, now);

            exam.ExamDate = newExamDate;
            exam.EndTime = newEndTime;
            exam.DurationMinutes = newDuration;

            if (string.IsNullOrWhiteSpace(exam.StartTime) ||
                (TimeSpan.TryParse(exam.StartTime, out var st) &&
                 TimeSpan.TryParse(exam.EndTime, out var et) &&
                 et <= st))
            {
                exam.StartTime = now.ToString("HH:mm");
            }

            if (exam.IsPublished)
            {
                exam.IsStarted = true;
            }

            exam.Questions = exam.QuestionIds
                .Select(id => AppServices.Questions.GetById(id))
                .Where(q => q != null)
                .Cast<Question>()
                .ToList();

            AppServices.Exams.Update(exam);

            if (IsEditMode && _editingExamId == exam.Id)
            {
                NewEndTime = exam.EndTime;
                NewDuration = exam.DurationMinutes;
            }

            // Yayında olan sınav için bağlı tüm öğrencilerin sayaçlarına ek süreyi anında eş zamanlı gönder
            await AppServices.Server.StartAsync(AppServices.DefaultPort);
            await AppServices.Server.ExtendExamTimeAsync(exam, extraMinutes);

            Reload(exam.Id);
            int connectedCount = AppServices.TcpServer.ClientCount;
            SetStatus($"'{exam.Title}' sınavına +{extraMinutes} dk ek süre eklendi (Yeni bitiş: {exam.EndTime}, {connectedCount} bağlı öğrenciye iletildi).", false);
        }
        catch (Exception ex)
        {
            SetStatus($"Ek süre eklenirken hata: {ex.Message}", true);
        }
    }

    private void SetStatus(string message, bool isError)
    {
        Status = message;
        IsErrorStatus = isError;
    }
}

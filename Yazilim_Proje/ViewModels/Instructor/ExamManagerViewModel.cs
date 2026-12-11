using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Network;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

public class SelectableQuestion : ObservableObject
{
    private bool _isSelected;
    public Question Question { get; }
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public SelectableQuestion(Question q, bool isSelected = false)
    {
        Question = q;
        _isSelected = isSelected;
    }
}

/// <summary>
/// KİŞİ 3: Sınav Oluşturma, Düzenleme, Yayınlama, Başlatma ve Bağlı Öğrencileri Canlı İzleme.
/// </summary>
public class ExamManagerViewModel : ObservableObject
{
    public ObservableCollection<Exam> Exams { get; } = new();
    public ObservableCollection<SelectableQuestion> Choices { get; } = new();
    public ObservableCollection<ConnectedStudentInfo> ConnectedStudents { get; } = new();

    public string ServerIpOnly => AppServices.GetLocalIpAddress();
    public int ServerPort => AppServices.DefaultPort;
    public string ServerIpInfo => $"{ServerIpOnly}:{ServerPort}";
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

    // Kodlama soruları puan ağırlıkları (yüzde olarak; toplamı 100 olmalı)
    private string _weightTestsPercent = "70";
    public string WeightTestsPercent { get => _weightTestsPercent; set { if (Set(ref _weightTestsPercent, value)) OnWeightsChanged(); } }

    private string _weightTimePercent = "20";
    public string WeightTimePercent { get => _weightTimePercent; set { if (Set(ref _weightTimePercent, value)) OnWeightsChanged(); } }

    private string _weightSpacePercent = "10";
    public string WeightSpacePercent { get => _weightSpacePercent; set { if (Set(ref _weightSpacePercent, value)) OnWeightsChanged(); } }

    public bool AreWeightsValid => TryReadWeights(out _);
    public string WeightSumText
    {
        get
        {
            int? a = ParsePercent(WeightTestsPercent), b = ParsePercent(WeightTimePercent), c = ParsePercent(WeightSpacePercent);
            if (a == null || b == null || c == null) return "Ağırlıklar 0 ile 100 arasında tam sayı olmalı";
            int sum = a.Value + b.Value + c.Value;
            return sum == 100 ? "Toplam %100 ✓" : $"Toplam %{sum} — 100 olmalı";
        }
    }

    private void OnWeightsChanged()
    {
        OnPropertyChanged(nameof(WeightSumText));
        OnPropertyChanged(nameof(AreWeightsValid));
    }

    private static int? ParsePercent(string? text)
        => int.TryParse(text?.Trim().TrimStart('%'), out var v) && v >= 0 && v <= 100 ? v : null;

    private bool TryReadWeights(out ScoreWeights weights)
    {
        weights = new ScoreWeights();
        int? a = ParsePercent(WeightTestsPercent), b = ParsePercent(WeightTimePercent), c = ParsePercent(WeightSpacePercent);
        if (a == null || b == null || c == null || a + b + c != 100) return false;
        weights = new ScoreWeights { TestCases = a.Value / 100.0, TimeComplexity = b.Value / 100.0, SpaceComplexity = c.Value / 100.0 };
        return true;
    }

    private void SetWeightFields(ScoreWeights? w)
    {
        w ??= new ScoreWeights();
        WeightTestsPercent = ((int)Math.Round(w.TestCases * 100)).ToString();
        WeightTimePercent = ((int)Math.Round(w.TimeComplexity * 100)).ToString();
        WeightSpacePercent = ((int)Math.Round(w.SpaceComplexity * 100)).ToString();
    }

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

    private Exam? _selected;
    public Exam? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelectedExam));
            }
        }
    }

    public bool HasSelectedExam => Selected != null;

    // Düzenleme (Edit) Durumu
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

    public int SelectedQuestionCount => Choices.Count(c => c.IsSelected);
    public string SelectedCountSummary => $"Seçilen Soru: {SelectedQuestionCount} / {Choices.Count}";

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
    public ICommand SelectAllQuestionsCommand { get; }
    public ICommand DeselectAllQuestionsCommand { get; }
    public ICommand ToggleStudentsPanelCommand { get; }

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
        SelectAllQuestionsCommand = new RelayCommand(() => ToggleAllQuestions(true));
        DeselectAllQuestionsCommand = new RelayCommand(() => ToggleAllQuestions(false));
        ToggleStudentsPanelCommand = new RelayCommand(() => IsStudentsPanelOpen = !IsStudentsPanelOpen);

        ReloadQuestions();
        Reload();
        RefreshConnectedStudents();

        // TCP dinleyiciyi başlat ve bağlı öğrencileri canlı takip et
        AppServices.TcpServer.ClientCountChanged += _ =>
        {
            Application.Current?.Dispatcher?.InvokeAsync(RefreshConnectedStudents);
        };
        AppServices.TcpServer.ConnectedStudentsChanged += () =>
        {
            Application.Current?.Dispatcher?.InvokeAsync(RefreshConnectedStudents);
        };
        _ = AppServices.Server.StartAsync(AppServices.DefaultPort);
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

    private void ReloadQuestions()
    {
        Choices.Clear();
        foreach (var q in AppServices.Questions.GetAll())
        {
            var selectable = new SelectableQuestion(q);
            selectable.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SelectableQuestion.IsSelected))
                {
                    OnPropertyChanged(nameof(SelectedQuestionCount));
                    OnPropertyChanged(nameof(SelectedCountSummary));
                }
            };
            Choices.Add(selectable);
        }
        OnPropertyChanged(nameof(SelectedQuestionCount));
        OnPropertyChanged(nameof(SelectedCountSummary));
    }

    private void Reload(int? selectId = null)
    {
        int? targetId = selectId ?? Selected?.Id;
        Exams.Clear();
        foreach (var e in AppServices.Exams.GetAll())
            Exams.Add(e);

        if (targetId.HasValue)
            Selected = Exams.FirstOrDefault(x => x.Id == targetId.Value);
    }

    private void ToggleAllQuestions(bool select)
    {
        foreach (var c in Choices)
            c.IsSelected = select;
    }

    private void LoadSelectedForEdit()
    {
        if (Selected == null) return;

        IsEditMode = true;
        _editingExamId = Selected.Id;

        NewTitle = Selected.Title;
        NewStartTime = string.IsNullOrWhiteSpace(Selected.StartTime)
            ? DateTime.Now.ToString("HH:mm")
            : Selected.StartTime;
        NewEndTime = string.IsNullOrWhiteSpace(Selected.EndTime)
            ? DateTime.Now.AddMinutes(Selected.DurationMinutes).ToString("HH:mm")
            : Selected.EndTime;
        NewDuration = Selected.DurationMinutes;
        IsInstructorStarted = Selected.IsInstructorStarted;
        SetWeightFields(Selected.Weights);

        var questionIdSet = new HashSet<int>(Selected.QuestionIds);
        foreach (var choice in Choices)
        {
            choice.IsSelected = questionIdSet.Contains(choice.Question.Id);
        }

        SetStatus($"Sınav #{_editingExamId} ('{Selected.Title}') düzenleme moduna alındı.", false);
    }

    private void CancelEdit()
    {
        IsEditMode = false;
        _editingExamId = 0;
        NewTitle = "";
        NewStartTime = DateTime.Now.ToString("HH:mm");
        NewEndTime = DateTime.Now.AddMinutes(30).ToString("HH:mm");
        NewDuration = 30;
        IsInstructorStarted = true;
        SetWeightFields(null);
        ToggleAllQuestions(false);
        SetStatus("Sınav düzenleme iptal edildi.", false);
    }

    private void SaveExam()
    {
        SetStatus("", false);

        var ids = Choices.Where(c => c.IsSelected).Select(c => c.Question.Id).ToList();
        if (string.IsNullOrWhiteSpace(NewTitle))
        {
            SetStatus("Lütfen sınav başlığını girin.", true);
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

        if (!TryReadWeights(out var weights))
        {
            SetStatus("Puan ağırlıkları 0-100 arası tam sayı olmalı ve toplamları 100 etmeli.", true);
            return;
        }

        try
        {
            var existingExam = IsEditMode ? Exams.FirstOrDefault(x => x.Id == _editingExamId) : null;

            var exam = new Exam
            {
                Id = IsEditMode ? _editingExamId : 0,
                Title = NewTitle.Trim(),
                DurationMinutes = NewDuration,
                StartTime = startTs.ToString(@"hh\:mm"),
                EndTime = endTs.ToString(@"hh\:mm"),
                IsInstructorStarted = IsInstructorStarted,
                IsPublished = existingExam?.IsPublished ?? false,
                IsStarted = existingExam?.IsStarted ?? false,
                QuestionIds = ids,
                Weights = weights
            };

            if (IsEditMode)
            {
                AppServices.Exams.Update(exam);
                AppServices.Logs.Log($"Sınav güncellendi: [ID: {exam.Id}] '{exam.Title}' ({exam.StartTime}-{exam.EndTime}, {exam.DurationMinutes} dk, {exam.StartModeText})");
                SetStatus($"'{exam.Title}' sınavı başarıyla güncellendi.", false);
            }
            else
            {
                AppServices.Exams.Add(exam);
                AppServices.Logs.Log($"Sınav oluşturuldu: [ID: {exam.Id}] '{exam.Title}' ({exam.StartTime}-{exam.EndTime}, {exam.DurationMinutes} dk, {exam.StartModeText})");
                SetStatus($"'{exam.Title}' sınavı başarıyla oluşturuldu.", false);
            }

            IsEditMode = false;
            _editingExamId = 0;
            NewTitle = "";
            NewStartTime = DateTime.Now.ToString("HH:mm");
            NewEndTime = DateTime.Now.AddMinutes(30).ToString("HH:mm");
            NewDuration = 30;
            IsInstructorStarted = true;
            SetWeightFields(null);
            ToggleAllQuestions(false);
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
            if (string.IsNullOrWhiteSpace(exam.StartTime) || string.IsNullOrWhiteSpace(exam.EndTime))
            {
                var now = DateTime.Now;
                exam.StartTime = now.ToString("HH:mm");
                exam.EndTime = now.AddMinutes(exam.DurationMinutes).ToString("HH:mm");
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
            if (string.IsNullOrWhiteSpace(exam.StartTime) || string.IsNullOrWhiteSpace(exam.EndTime))
            {
                var now = DateTime.Now;
                exam.StartTime = now.ToString("HH:mm");
                exam.EndTime = now.AddMinutes(exam.DurationMinutes).ToString("HH:mm");
            }

            exam.IsPublished = true;
            exam.IsStarted = true;
            exam.Questions = exam.QuestionIds.Select(id => AppServices.Questions.GetById(id)).Where(q => q != null).ToList()!;
            AppServices.Exams.Update(exam);

            // TCP sunucuyu garantiye alıp tüm öğrencilere başlatma bilgisini yayınla
            await AppServices.Server.StartAsync(AppServices.DefaultPort);
            await AppServices.Server.BroadcastExamAsync(exam);

            AppServices.Logs.Log($"Sınav eğitmen tarafından başlatıldı: [ID: {exam.Id}] '{exam.Title}'");
            Reload(exam.Id);
            SetStatus($"'{exam.Title}' sınavı başlatıldı!", false);
            MessageBox.Show(
                $"'{exam.Title}' sınavı başlatıldı. Öğrencilerin ekranında sınav butonu aktifleşti.",
                "Sınav Başlatıldı",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SetStatus($"Sınav başlatılırken hata: {ex.Message}", true);
        }
    }

    private void SetStatus(string message, bool isError)
    {
        Status = message;
        IsErrorStatus = isError;
    }
}

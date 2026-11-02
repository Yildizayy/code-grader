using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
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
/// KİŞİ 3: Sınav Oluşturma, Düzenleme ve Dağıtma (Hafta 2).
/// - Başlık ve süre (dakika) belirleme
/// - Soru seçerken tür, kategori ve metni zengin gösterme
/// - Seçilen soru sayısını canlı gösterme
/// - Sınav oluşturma ve mevcut sınavı GÜNCELLEME (Edit modu)
/// - Sınav silme (onay pencereli)
/// - Kişi 2'nin sunucusuna sınav dağıtımı (Broadcast)
/// </summary>
public class ExamManagerViewModel : ObservableObject
{
    public ObservableCollection<Exam> Exams { get; } = new();
    public ObservableCollection<SelectableQuestion> Choices { get; } = new();

    private string _newTitle = "";
    public string NewTitle { get => _newTitle; set => Set(ref _newTitle, value); }

    private int _newDuration = 30;
    public int NewDuration { get => _newDuration; set => Set(ref _newDuration, value); }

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
    public ICommand SelectAllQuestionsCommand { get; }
    public ICommand DeselectAllQuestionsCommand { get; }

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
        BroadcastCommand = new RelayCommand(async () => await BroadcastAsync());
        SelectAllQuestionsCommand = new RelayCommand(() => ToggleAllQuestions(true));
        DeselectAllQuestionsCommand = new RelayCommand(() => ToggleAllQuestions(false));

        ReloadQuestions();
        Reload();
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

    private void Reload()
    {
        Exams.Clear();
        foreach (var e in AppServices.Exams.GetAll())
            Exams.Add(e);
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
        NewDuration = Selected.DurationMinutes;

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
        NewDuration = 30;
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

        if (ids.Count == 0)
        {
            SetStatus("Lütfen sınav için en az bir soru seçin.", true);
            return;
        }

        if (NewDuration <= 0)
        {
            SetStatus("Sınav süresi 0'dan büyük olmalıdır.", true);
            return;
        }

        try
        {
            var exam = new Exam
            {
                Id = IsEditMode ? _editingExamId : 0,
                Title = NewTitle.Trim(),
                DurationMinutes = NewDuration,
                QuestionIds = ids
            };

            if (IsEditMode)
            {
                AppServices.Exams.Update(exam);
                AppServices.Logs.Log($"Sınav güncellendi: [ID: {exam.Id}] '{exam.Title}' (Süre: {exam.DurationMinutes} dk, Soru: {ids.Count})");
                SetStatus($"'{exam.Title}' sınavı başarıyla güncellendi.", false);
            }
            else
            {
                AppServices.Exams.Add(exam);
                AppServices.Logs.Log($"Sınav oluşturuldu: [ID: {exam.Id}] '{exam.Title}' (Süre: {exam.DurationMinutes} dk, Soru: {ids.Count})");
                SetStatus($"'{exam.Title}' sınavı başarıyla oluşturuldu.", false);
            }

            IsEditMode = false;
            _editingExamId = 0;
            NewTitle = "";
            NewDuration = 30;
            ToggleAllQuestions(false);
            Reload();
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

    private async Task BroadcastAsync()
    {
        if (Selected == null)
        {
            SetStatus("Önce öğrencilere dağıtmak istediğiniz sınavı seçin.", true);
            return;
        }

        try
        {
            await AppServices.Server.BroadcastExamAsync(Selected);
            AppServices.Logs.Log($"Sınav dağıtıldı: [ID: {Selected.Id}] '{Selected.Title}' ({Selected.QuestionIds.Count} soru, {Selected.DurationMinutes} dk)");
            SetStatus($"'{Selected.Title}' başarıyla öğrencilere dağıtıldı.", false);
            MessageBox.Show($"'{Selected.Title}' başarıyla tüm bağlı öğrencilere gönderildi.", "Sınav Dağıtıldı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SetStatus($"Sınav dağıtılırken hata: {ex.Message}", true);
        }
    }

    private void SetStatus(string message, bool isError)
    {
        Status = message;
        IsErrorStatus = isError;
    }
}

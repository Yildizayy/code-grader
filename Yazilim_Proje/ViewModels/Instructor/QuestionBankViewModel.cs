using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>
/// KİŞİ 3: Soru Bankası Yönetimi (Hafta 1 & Hafta 2).
/// - Soru ekleme ve DÜZENLEME (Update modu)
/// - Soru metninde canlı ARAMA
/// - Kategoriye göre FİLTRELEME
/// - Çoktan seçmeli, Klasik ve Kodlama tipleri
/// - Onay pencereli güvenli silme
/// </summary>
public class QuestionBankViewModel : ObservableObject
{
    private readonly IQuestionRepository _repo = AppServices.Questions;
    private readonly List<Question> _allQuestions = new();

    public ObservableCollection<Question> Questions { get; } = new();
    public ObservableCollection<string> ExistingCategories { get; } = new();
    public ObservableCollection<string> FilterCategories { get; } = new();
    public QuestionType[] Types { get; } = Enum.GetValues<QuestionType>();

    private Question? _selected;
    public Question? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelectedQuestion));
                if (value != null && !IsEditMode)
                {
                    // Seçilen soruyu incelemek veya düzenlemek için hazır tut
                }
            }
        }
    }

    public bool HasSelectedQuestion => Selected != null;

    // Arama ve Filtreleme
    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value))
                ApplyFilter();
        }
    }

    private string _selectedFilterCategory = "Tümü";
    public string SelectedFilterCategory
    {
        get => _selectedFilterCategory;
        set
        {
            if (Set(ref _selectedFilterCategory, value))
                ApplyFilter();
        }
    }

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

    public string FormTitle => IsEditMode ? "Soruyu Düzenle" : "Yeni Soru Ekle";
    public string SaveButtonText => IsEditMode ? "Değişiklikleri Güncelle" : "Soruyu Kaydet";

    private int _editingQuestionId;

    // Form Alanları
    private QuestionType _newType = QuestionType.MultipleChoice;
    public QuestionType NewType
    {
        get => _newType;
        set
        {
            if (Set(ref _newType, value))
            {
                OnPropertyChanged(nameof(IsMultipleChoice));
                OnPropertyChanged(nameof(IsClassic));
                OnPropertyChanged(nameof(IsCoding));
            }
        }
    }

    public bool IsMultipleChoice => NewType == QuestionType.MultipleChoice;
    public bool IsClassic => NewType == QuestionType.Classic;
    public bool IsCoding => NewType == QuestionType.Coding;

    private string _newCategory = "";
    public string NewCategory { get => _newCategory; set => Set(ref _newCategory, value); }

    private string _newText = "";
    public string NewText { get => _newText; set => Set(ref _newText, value); }

    private string _newOptions = "";
    public string NewOptions { get => _newOptions; set => Set(ref _newOptions, value); }

    private int _newCorrectNumber = 1;
    public int NewCorrectNumber { get => _newCorrectNumber; set => Set(ref _newCorrectNumber, value); }

    private string _newAnswerKey = "";
    public string NewAnswerKey { get => _newAnswerKey; set => Set(ref _newAnswerKey, value); }

    private string _newTimeComplexity = "";
    public string NewTimeComplexity { get => _newTimeComplexity; set => Set(ref _newTimeComplexity, value); }

    private string _newSpaceComplexity = "";
    public string NewSpaceComplexity { get => _newSpaceComplexity; set => Set(ref _newSpaceComplexity, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _isErrorStatus;
    public bool IsErrorStatus { get => _isErrorStatus; set => Set(ref _isErrorStatus, value); }

    public ICommand AddCommand { get; }
    public ICommand EditSelectedCommand { get; }
    public ICommand CancelEditCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand ClearFormCommand { get; }
    public ICommand ClearFilterCommand { get; }

    public QuestionBankViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Soru Bankasına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        AddCommand = new RelayCommand(SaveQuestion);
        EditSelectedCommand = new RelayCommand(LoadSelectedForEdit);
        CancelEditCommand = new RelayCommand(CancelEdit);
        DeleteCommand = new RelayCommand(Delete);
        ClearFormCommand = new RelayCommand(ClearForm);
        ClearFilterCommand = new RelayCommand(ClearFilter);

        Reload();
    }

    private void Reload()
    {
        _allQuestions.Clear();
        ExistingCategories.Clear();
        FilterCategories.Clear();

        FilterCategories.Add("Tümü");
        var categories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var q in _repo.GetAll())
        {
            _allQuestions.Add(q);
            if (!string.IsNullOrWhiteSpace(q.Category))
                categories.Add(q.Category.Trim());
        }

        foreach (var cat in categories.OrderBy(c => c))
        {
            ExistingCategories.Add(cat);
            FilterCategories.Add(cat);
        }

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        IEnumerable<Question> query = _allQuestions;

        if (!string.IsNullOrWhiteSpace(SelectedFilterCategory) && SelectedFilterCategory != "Tümü")
        {
            query = query.Where(q => string.Equals(q.Category, SelectedFilterCategory, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var search = SearchText.Trim();
            query = query.Where(q =>
                q.Text.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                q.Category.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                q.Type.ToString().Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        Questions.Clear();
        foreach (var q in query)
            Questions.Add(q);
    }

    private void ClearFilter()
    {
        SearchText = "";
        SelectedFilterCategory = "Tümü";
    }

    private void LoadSelectedForEdit()
    {
        if (Selected == null) return;

        IsEditMode = true;
        _editingQuestionId = Selected.Id;

        NewType = Selected.Type;
        NewCategory = Selected.Category;
        NewText = Selected.Text;
        NewAnswerKey = Selected.AnswerKey;
        NewTimeComplexity = Selected.ExpectedTimeComplexity;
        NewSpaceComplexity = Selected.ExpectedSpaceComplexity;

        if (Selected.Type == QuestionType.MultipleChoice)
        {
            NewOptions = string.Join(Environment.NewLine, Selected.Options);
            NewCorrectNumber = Selected.CorrectOptionIndex + 1;
        }
        else
        {
            NewOptions = "";
            NewCorrectNumber = 1;
        }

        SetStatus($"Soru #{_editingQuestionId} düzenleme moduna alındı.", false);
    }

    private void CancelEdit()
    {
        IsEditMode = false;
        _editingQuestionId = 0;
        ClearForm();
        SetStatus("Düzenleme iptal edildi.", false);
    }

    private void SaveQuestion()
    {
        SetStatus("", false);

        if (string.IsNullOrWhiteSpace(NewText))
        {
            SetStatus("Lütfen soru metnini yazın.", true);
            return;
        }

        var q = new Question
        {
            Id = IsEditMode ? _editingQuestionId : 0,
            Type = NewType,
            Category = string.IsNullOrWhiteSpace(NewCategory) ? "Genel" : NewCategory.Trim(),
            Text = NewText.Trim(),
            AnswerKey = NewAnswerKey.Trim(),
            ExpectedTimeComplexity = NewTimeComplexity.Trim(),
            ExpectedSpaceComplexity = NewSpaceComplexity.Trim(),
        };

        if (NewType == QuestionType.MultipleChoice)
        {
            var options = NewOptions
                .Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(o => o.Trim())
                .Where(o => !string.IsNullOrEmpty(o))
                .ToList();

            if (options.Count < 2)
            {
                SetStatus("Çoktan seçmeli soru için en az 2 şık girmelisiniz.", true);
                return;
            }

            if (NewCorrectNumber < 1 || NewCorrectNumber > options.Count)
            {
                SetStatus($"Doğru şık numarası 1 ile {options.Count} arasında olmalıdır.", true);
                return;
            }

            q.Options = options;
            q.CorrectOptionIndex = NewCorrectNumber - 1;
        }
        else if (NewType == QuestionType.Classic)
        {
            if (string.IsNullOrWhiteSpace(NewAnswerKey))
            {
                SetStatus("Klasik soru için cevap anahtarı metnini girmelisiniz.", true);
                return;
            }
        }

        try
        {
            if (IsEditMode)
            {
                _repo.Update(q);
                AppServices.Logs.Log($"Soru güncellendi: [ID: {q.Id}, Tip: {q.Type}] {q.Text}");
                SetStatus("Soru başarıyla güncellendi.", false);
            }
            else
            {
                _repo.Add(q);
                AppServices.Logs.Log($"Soru eklendi: [ID: {q.Id}, Tip: {q.Type}, Kategori: {q.Category}] {q.Text}");
                SetStatus("Soru başarıyla kaydedildi.", false);
            }

            IsEditMode = false;
            _editingQuestionId = 0;
            Reload();
            ClearForm();
        }
        catch (Exception ex)
        {
            SetStatus($"İşlem sırasında hata oluştu: {ex.Message}", true);
        }
    }

    private void Delete()
    {
        if (Selected == null)
        {
            SetStatus("Lütfen silmek istediğiniz soruyu listeden seçin.", true);
            return;
        }

        var questionToDelete = Selected;

        var result = MessageBox.Show(
            $"Seçilen soru silinecektir:\n\n\"{questionToDelete.Text}\"\n\nOnaylıyor musunuz?",
            "Soru Silme Onayı",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            _repo.Delete(questionToDelete.Id);
            AppServices.Logs.Log($"Soru silindi: [ID: {questionToDelete.Id}] {questionToDelete.Text}");

            if (IsEditMode && _editingQuestionId == questionToDelete.Id)
                CancelEdit();

            Reload();
            SetStatus("Soru başarıyla silindi.", false);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(ex.Message, "Silme Engellendi", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetStatus(ex.Message, true);
        }
        catch (Exception ex)
        {
            SetStatus($"Soru silinirken hata: {ex.Message}", true);
        }
    }

    private void ClearForm()
    {
        NewText = "";
        NewOptions = "";
        NewAnswerKey = "";
        NewCorrectNumber = 1;
        NewTimeComplexity = "";
        NewSpaceComplexity = "";
    }

    private void SetStatus(string message, bool isError)
    {
        Status = message;
        IsErrorStatus = isError;
    }
}

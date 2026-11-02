using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>
/// KİŞİ 3: Soru Bankası Yönetimi (Hafta 1 & Hafta 2).
/// - Çoktan seçmeli, Klasik ve Kodlama soruları ekleme
/// - Klasik sorular için cevap anahtarı metni belirleme
/// - Kategori listeleme ve serbest kategori tanımlama
/// - Eksiksiz doğrulama (boş metin, şık sayısı, doğru şık kontrolü vb.)
/// - Onay pencereli ve ilişkisel veri korumalı soru silme
/// </summary>
public class QuestionBankViewModel : ObservableObject
{
    private readonly IQuestionRepository _repo = AppServices.Questions;

    public ObservableCollection<Question> Questions { get; } = new();
    public ObservableCollection<string> ExistingCategories { get; } = new();
    public QuestionType[] Types { get; } = Enum.GetValues<QuestionType>();

    private Question? _selected;
    public Question? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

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

    // Çoktan seçmeli alanları
    private string _newOptions = "";
    public string NewOptions { get => _newOptions; set => Set(ref _newOptions, value); }

    private int _newCorrectNumber = 1;
    public int NewCorrectNumber { get => _newCorrectNumber; set => Set(ref _newCorrectNumber, value); }

    // Klasik soru cevap anahtarı
    private string _newAnswerKey = "";
    public string NewAnswerKey { get => _newAnswerKey; set => Set(ref _newAnswerKey, value); }

    // Kodlama sorusu karmaşıklıkları
    private string _newTimeComplexity = "";
    public string NewTimeComplexity { get => _newTimeComplexity; set => Set(ref _newTimeComplexity, value); }

    private string _newSpaceComplexity = "";
    public string NewSpaceComplexity { get => _newSpaceComplexity; set => Set(ref _newSpaceComplexity, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _isErrorStatus;
    public bool IsErrorStatus { get => _isErrorStatus; set => Set(ref _isErrorStatus, value); }

    public ICommand AddCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand ClearFormCommand { get; }

    public QuestionBankViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Soru Bankasına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        AddCommand = new RelayCommand(Add);
        DeleteCommand = new RelayCommand(Delete);
        ClearFormCommand = new RelayCommand(ClearForm);

        Reload();
    }

    private void Reload()
    {
        Questions.Clear();
        ExistingCategories.Clear();

        var categories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var q in _repo.GetAll())
        {
            Questions.Add(q);
            if (!string.IsNullOrWhiteSpace(q.Category))
                categories.Add(q.Category.Trim());
        }

        foreach (var cat in categories.OrderBy(c => c))
        {
            ExistingCategories.Add(cat);
        }
    }

    private void Add()
    {
        SetStatus("", false);

        // 1. Soru metni kontrolü
        if (string.IsNullOrWhiteSpace(NewText))
        {
            SetStatus("Lütfen soru metnini yazın.", true);
            return;
        }

        var q = new Question
        {
            Type = NewType,
            Category = string.IsNullOrWhiteSpace(NewCategory) ? "Genel" : NewCategory.Trim(),
            Text = NewText.Trim(),
            AnswerKey = NewAnswerKey.Trim(),
            ExpectedTimeComplexity = NewTimeComplexity.Trim(),
            ExpectedSpaceComplexity = NewSpaceComplexity.Trim(),
        };

        // 2. Çoktan seçmeli soru doğrulamaları
        if (NewType == QuestionType.MultipleChoice)
        {
            var options = NewOptions
                .Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(o => o.Trim())
                .Where(o => !string.IsNullOrEmpty(o))
                .ToList();

            if (options.Count < 2)
            {
                SetStatus("Çoktan seçmeli soru için en az 2 şık girmelisiniz (her satıra bir şık).", true);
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
            // 3. Klasik soru doğrulama
            if (string.IsNullOrWhiteSpace(NewAnswerKey))
            {
                SetStatus("Klasik soru için puanlamada kullanılacak cevap anahtarı metnini girmelisiniz.", true);
                return;
            }
        }

        try
        {
            _repo.Add(q);
            AppServices.Logs.Log($"Soru eklendi: [ID: {q.Id}, Tip: {q.Type}, Kategori: {q.Category}] {q.Text}");

            Reload();
            ClearForm();
            SetStatus("Soru başarıyla kaydedildi.", false);
        }
        catch (Exception ex)
        {
            SetStatus($"Soru kaydedilirken hata oluştu: {ex.Message}", true);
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

        // Onay Penceresi (Hafta 1 gereksinimi)
        var result = MessageBox.Show(
            $"Seçilen soru silinecektir:\n\n\"{questionToDelete.Text}\"\n\nOnaylıyor musunuz?",
            "Soru Silme Onayı",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            _repo.Delete(questionToDelete.Id);
            AppServices.Logs.Log($"Soru silindi: [ID: {questionToDelete.Id}] {questionToDelete.Text}");

            Reload();
            SetStatus("Soru başarıyla silindi.", false);
        }
        catch (InvalidOperationException ex)
        {
            // Sınavda kullanılan soru kısıtı
            MessageBox.Show(
                ex.Message,
                "Silme Engellendi",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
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

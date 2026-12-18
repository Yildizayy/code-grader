using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>Kodlama sorusu formundaki tek bir test senaryosu satırı (girdi + beklenen çıktı).</summary>
public class TestCaseRow : ObservableObject
{
    private int _number;
    public int Number { get => _number; set => Set(ref _number, value); }

    private string _input = "";
    public string Input { get => _input; set => Set(ref _input, value); }

    private string _expectedOutput = "";
    public string ExpectedOutput { get => _expectedOutput; set => Set(ref _expectedOutput, value); }
}

/// <summary>
/// Eğitmen soru bankası ekranının ViewModel'i: soru ekleme/düzenleme, kategori ve metin bazlı
/// filtreleme, çoktan seçmeli şablon yönetimi ve güvenli silme işlemlerini yürütür.
/// </summary>
public class QuestionBankViewModel : ObservableObject
{
    public const string AllCategoriesLabel = "Tüm Kategoriler";
    public const string AllTypesLabel = "Tümü";

    public const string DefaultCodingAnswerKey =
        "#include <stdio.h>\r\n\r\nint main() {\r\n    \r\n    return 0;\r\n}";

    private static readonly Regex OptionLineRegex =
        new(@"^\s*([A-Fa-f])\s*[\)\.\-\:]\s*(.*)$", RegexOptions.Compiled);

    private readonly IQuestionRepository _repo = AppServices.Questions;
    private readonly List<Question> _allQuestions = new();
    private bool _isUpdatingTemplate;
    private bool _isReloading;

    public ObservableCollection<Question> Questions { get; } = new();
    public ObservableCollection<string> ExistingCategories { get; } = new();
    public ObservableCollection<string> FilterCategories { get; } = new();
    public string[] FilterTypes { get; } = { AllTypesLabel, "Kodlama", "Klasik", "Çoktan Seçmeli" };

    public const string AllSourcesLabel = "Tüm Sorular";
    public const string MineLabel = "Benim Sorularım";
    public const string MySharedLabel = "Havuza Eklediklerim";
    public const string OthersLabel = "Diğer Eğitmenlerin (Havuz)";
    public string[] FilterSources { get; } = { AllSourcesLabel, MineLabel, MySharedLabel, OthersLabel };

    private string _selectedFilterSource = AllSourcesLabel;
    public string SelectedFilterSource
    {
        get => _selectedFilterSource;
        set
        {
            if (Set(ref _selectedFilterSource, value) && !_isReloading)
                ApplyFilter();
        }
    }

    private bool _newIsShared;
    /// <summary>Soru havuzuna eklensin mi? İşaretliyse tüm eğitmenler görür ve sınavlarında kullanabilir.</summary>
    public bool NewIsShared { get => _newIsShared; set => Set(ref _newIsShared, value); }
    public QuestionType[] Types { get; } = Enum.GetValues<QuestionType>();

    // Çoktan seçmeli sorularda desteklenen şık sayıları (2'den 5'e kadar A-E)
    public int[] OptionCounts { get; } = { 2, 3, 4, 5 };

    // Kodlama sorusu: test senaryoları ve beklenen karmaşıklık seçenekleri
    public ObservableCollection<TestCaseRow> TestCases { get; } = new();
    public string[] ComplexityOptions { get; } = ComplexityClasses.All;
    public string TestCaseCountText => $"{TestCases.Count} test senaryosu";

    // Doğru cevap ComboBox'ında şık metinlerini soru alanıyla uyumlu ("A) ...") göstermek için kullanılır
    public ObservableCollection<string> AnswerChoiceOptions { get; } = new();

    private Question? _selected;
    public Question? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                OnPropertyChanged(nameof(HasSelectedQuestion));
            }
        }
    }

    public bool HasSelectedQuestion => Selected != null;

    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value) && !_isReloading)
                ApplyFilter();
        }
    }

    private string _selectedFilterType = AllTypesLabel;
    public string SelectedFilterType
    {
        get => _selectedFilterType;
        set
        {
            if (Set(ref _selectedFilterType, value) && !_isReloading)
                ApplyFilter();
        }
    }

    private string _selectedFilterCategory = AllCategoriesLabel;
    public string SelectedFilterCategory
    {
        get => _selectedFilterCategory;
        set
        {
            if (Set(ref _selectedFilterCategory, value) && !_isReloading)
                ApplyFilter();
        }
    }

    public string FilteredCountText => $"Listelenen Soru: {Questions.Count} / {_allQuestions.Count}";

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

    private QuestionType _newType = QuestionType.MultipleChoice;
    public QuestionType NewType
    {
        get => _newType;
        set
        {
            var previousType = _newType;
            if (Set(ref _newType, value))
            {
                OnPropertyChanged(nameof(IsMultipleChoice));
                OnPropertyChanged(nameof(IsClassic));
                OnPropertyChanged(nameof(IsCoding));
                OnQuestionTypeChanged(previousType, value);
            }
        }
    }

    public bool IsMultipleChoice => NewType == QuestionType.MultipleChoice;
    public bool IsClassic => NewType == QuestionType.Classic;
    public bool IsCoding => NewType == QuestionType.Coding;

    private int _selectedOptionCount = 4;
    public int SelectedOptionCount
    {
        get => _selectedOptionCount;
        set
        {
            int clamped = Math.Clamp(value, 2, 5);
            if (Set(ref _selectedOptionCount, clamped))
            {
                if (IsMultipleChoice && !_isUpdatingTemplate)
                {
                    ApplyMultipleChoiceTemplateToText();
                    RefreshAnswerChoiceOptions();
                }
            }
        }
    }

    private int _selectedCorrectOptionIndex = 0;
    public int SelectedCorrectOptionIndex
    {
        get => _selectedCorrectOptionIndex;
        set
        {
            if (Set(ref _selectedCorrectOptionIndex, value))
            {
                if (value >= 0)
                    _newCorrectNumber = value + 1;
            }
        }
    }

    private string _newCategory = "";
    public string NewCategory { get => _newCategory; set => Set(ref _newCategory, value); }

    private string _newText = "";
    public string NewText
    {
        get => _newText;
        set
        {
            if (Set(ref _newText, value))
            {
                if (IsMultipleChoice && !_isUpdatingTemplate)
                {
                    RefreshAnswerChoiceOptions();
                }
            }
        }
    }

    private string _newOptions = "";
    public string NewOptions { get => _newOptions; set => Set(ref _newOptions, value); }

    private int _newCorrectNumber = 1;
    public int NewCorrectNumber
    {
        get => _newCorrectNumber;
        set
        {
            if (Set(ref _newCorrectNumber, value))
                SelectedCorrectOptionIndex = Math.Max(0, value - 1);
        }
    }

    private string _newAnswerKey = "";
    public string NewAnswerKey { get => _newAnswerKey; set => Set(ref _newAnswerKey, value); }

    private string _newTimeComplexity = "";
    public string NewTimeComplexity { get => _newTimeComplexity; set => Set(ref _newTimeComplexity, value); }

    private string _newSpaceComplexity = "";
    public string NewSpaceComplexity { get => _newSpaceComplexity; set => Set(ref _newSpaceComplexity, value); }

    private bool _newProvideStarterCode = true;
    public bool NewProvideStarterCode { get => _newProvideStarterCode; set => Set(ref _newProvideStarterCode, value); }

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
    public ICommand AddTestCaseCommand { get; }
    public ICommand RemoveTestCaseCommand { get; }

    public QuestionBankViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Student && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            throw new UnauthorizedAccessException("Yetkisiz erişim.");
        }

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
        AddTestCaseCommand = new RelayCommand(() => AddTestCase());
        RemoveTestCaseCommand = new RelayCommand(p => RemoveTestCase(p as TestCaseRow));
        TestCases.CollectionChanged += (_, _) => OnPropertyChanged(nameof(TestCaseCountText));

        Reload();
        InitializeFormForCurrentType();
    }

    private void OnQuestionTypeChanged(QuestionType previousType, QuestionType newType)
    {
        if (_isUpdatingTemplate) return;

        // Çoktan seçmeliden klasik/kodlama tipine geçerken alttaki A) B) C) şık satırlarını soru kökünden ayıkla
        if (previousType == QuestionType.MultipleChoice && newType != QuestionType.MultipleChoice)
        {
            var (stem, _) = ParseMultipleChoiceText(NewText);
            _isUpdatingTemplate = true;
            NewText = stem;
            _isUpdatingTemplate = false;
        }

        if (newType == QuestionType.MultipleChoice)
        {
            ApplyMultipleChoiceTemplateToText();
            RefreshAnswerChoiceOptions();
        }
        else if (newType == QuestionType.Coding)
        {
            if (TestCases.Count == 0) AddTestCase();
        }
        else if (newType == QuestionType.Classic)
        {
            if (NormalizeLineEndings(NewAnswerKey) == NormalizeLineEndings(DefaultCodingAnswerKey))
            {
                NewAnswerKey = "";
            }
        }
    }

    private void InitializeFormForCurrentType()
    {
        if (IsMultipleChoice)
        {
            ApplyMultipleChoiceTemplateToText();
            RefreshAnswerChoiceOptions();
        }
        else if (IsCoding)
        {
            if (TestCases.Count == 0) AddTestCase();
        }
    }

    private void AddTestCase(string input = "", string expectedOutput = "")
    {
        TestCases.Add(new TestCaseRow { Input = input, ExpectedOutput = expectedOutput });
        RenumberTestCases();
    }

    private void RemoveTestCase(TestCaseRow? row)
    {
        if (row == null) return;
        TestCases.Remove(row);
        RenumberTestCases();
    }

    private void RenumberTestCases()
    {
        for (int i = 0; i < TestCases.Count; i++)
            TestCases[i].Number = i + 1;
    }

    /// <summary>
    /// Soru metni içerisine seçilen şık sayısına göre A), B), C), D)... şablonunu yerleştirir.
    /// Kullanıcının yazdığı soru kökünü ve mevcut şık metinlerini korur.
    /// </summary>
    private void ApplyMultipleChoiceTemplateToText()
    {
        var (stem, optionMap) = ParseMultipleChoiceText(NewText);
        var lines = new List<string>();

        if (!string.IsNullOrWhiteSpace(stem))
        {
            lines.Add(stem.TrimEnd());
        }
        else
        {
            // Soru metni için üstte boş satır bırak
            lines.Add("");
        }

        for (int i = 0; i < SelectedOptionCount; i++)
        {
            char letter = (char)('A' + i);
            string existingVal = optionMap.TryGetValue(i, out var val) ? val : "";
            lines.Add($"{letter}) {existingVal}");
        }

        _isUpdatingTemplate = true;
        NewText = string.Join(Environment.NewLine, lines);
        _isUpdatingTemplate = false;
    }

    /// <summary>
    /// Cevap anahtarındaki şık listesini (A) ..., B) ..., C) ..., D) ...) soru metnindeki şıklarla aynı formatta günceller.
    /// </summary>
    private void RefreshAnswerChoiceOptions()
    {
        var (_, optionMap) = ParseMultipleChoiceText(NewText);
        int previousIndex = SelectedCorrectOptionIndex >= 0 ? SelectedCorrectOptionIndex : 0;

        AnswerChoiceOptions.Clear();
        for (int i = 0; i < SelectedOptionCount; i++)
        {
            char letter = (char)('A' + i);
            string text = optionMap.TryGetValue(i, out var val) && !string.IsNullOrWhiteSpace(val)
                ? $"{letter}) {val.Trim()}"
                : $"{letter})";
            AnswerChoiceOptions.Add(text);
        }

        SelectedCorrectOptionIndex = Math.Clamp(previousIndex, 0, Math.Max(0, SelectedOptionCount - 1));
    }

    private static (string Stem, Dictionary<int, string> Options) ParseMultipleChoiceText(string rawText)
    {
        var stemLines = new List<string>();
        var options = new Dictionary<int, string>();
        bool seenAnyOption = false;

        if (!string.IsNullOrEmpty(rawText))
        {
            var lines = rawText.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            foreach (var line in lines)
            {
                var match = OptionLineRegex.Match(line);
                if (match.Success)
                {
                    char letter = char.ToUpperInvariant(match.Groups[1].Value[0]);
                    int idx = letter - 'A';
                    if (idx >= 0 && idx < 6)
                    {
                        seenAnyOption = true;
                        options[idx] = match.Groups[2].Value.Trim();
                        continue;
                    }
                }

                if (!seenAnyOption)
                {
                    stemLines.Add(line);
                }
            }
        }

        string stem = string.Join(Environment.NewLine, stemLines).Trim();
        return (stem, options);
    }

    private static string NormalizeLineEndings(string s) => (s ?? "").Replace("\r\n", "\n").Trim();

    private void Reload()
    {
        string previousFilter = _selectedFilterCategory;
        _isReloading = true;

        _allQuestions.Clear();
        ExistingCategories.Clear();
        FilterCategories.Clear();

        FilterCategories.Add(AllCategoriesLabel);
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

        _isReloading = false;

        string targetFilter = (!string.IsNullOrWhiteSpace(previousFilter) && FilterCategories.Contains(previousFilter))
            ? previousFilter
            : AllCategoriesLabel;

        _selectedFilterCategory = targetFilter;
        OnPropertyChanged(nameof(SelectedFilterCategory));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        IEnumerable<Question> query = _allQuestions;

        var selectedType = QuestionTypeToTurkishConverter.FromTurkishFilter(SelectedFilterType);
        if (selectedType.HasValue)
        {
            query = query.Where(q => q.Type == selectedType.Value);
        }

        query = SelectedFilterSource switch
        {
            MineLabel => query.Where(q => !q.IsOthers),
            MySharedLabel => query.Where(q => !q.IsOthers && q.IsShared),
            OthersLabel => query.Where(q => q.IsOthers),
            _ => query
        };

        if (!string.IsNullOrWhiteSpace(SelectedFilterCategory) &&
            SelectedFilterCategory != AllCategoriesLabel &&
            SelectedFilterCategory != "Tümü")
        {
            query = query.Where(q => string.Equals(q.Category?.Trim(), SelectedFilterCategory.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var search = SearchText.Trim();
            query = query.Where(q =>
                q.Text.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                q.Category.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                QuestionTypeToTurkishConverter.ToTurkish(q.Type).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                q.Type.ToString().Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        Questions.Clear();
        foreach (var q in query)
            Questions.Add(q);

        OnPropertyChanged(nameof(FilteredCountText));
    }

    private void ClearFilter()
    {
        SearchText = "";
        SelectedFilterType = AllTypesLabel;
        SelectedFilterCategory = AllCategoriesLabel;
        SelectedFilterSource = AllSourcesLabel;
    }

    /// <summary>Başka eğitmenin sorusu düzenlenemez ve silinemez; yalnızca sınavda kullanılabilir.</summary>
    private bool BlockIfOthers(Question q, string action)
    {
        if (!q.IsOthers) return false;
        string owner = string.IsNullOrWhiteSpace(q.OwnerName) ? "başka bir eğitmen" : q.OwnerName;
        SetStatus($"Bu soru havuzdan geliyor ve {owner} tarafından eklendi. Yalnızca ekleyen eğitmen {action}; siz bu soruyu sınavlarınızda kullanabilirsiniz.", true);
        return true;
    }

    private void LoadSelectedForEdit()
    {
        if (Selected == null) return;
        if (BlockIfOthers(Selected, "düzenleyebilir")) return;

        IsEditMode = true;
        _editingQuestionId = Selected.Id;

        _isUpdatingTemplate = true;
        NewType = Selected.Type;
        NewCategory = Selected.Category;
        NewTimeComplexity = ComplexityClasses.Normalize(Selected.ExpectedTimeComplexity);
        NewSpaceComplexity = ComplexityClasses.Normalize(Selected.ExpectedSpaceComplexity);
        TestCases.Clear();
        foreach (var tc in Selected.TestCases)
            AddTestCase(tc.Input, tc.ExpectedOutput);
        NewProvideStarterCode = Selected.ProvideStarterCode;
        NewIsShared = Selected.IsShared;

        if (Selected.Type == QuestionType.MultipleChoice)
        {
            int count = Selected.Options.Count >= 2 ? Math.Clamp(Selected.Options.Count, 2, 5) : 4;
            _selectedOptionCount = count;
            OnPropertyChanged(nameof(SelectedOptionCount));

            var lines = new List<string> { Selected.Text.Trim() };
            for (int i = 0; i < count; i++)
            {
                char letter = (char)('A' + i);
                string rawOpt = i < Selected.Options.Count ? Selected.Options[i].Trim() : "";
                var m = OptionLineRegex.Match(rawOpt);
                string cleanOpt = m.Success ? m.Groups[2].Value.Trim() : rawOpt;
                lines.Add($"{letter}) {cleanOpt}");
            }

            NewText = string.Join(Environment.NewLine, lines);
            NewAnswerKey = "";
            _isUpdatingTemplate = false;

            RefreshAnswerChoiceOptions();
            SelectedCorrectOptionIndex = Math.Clamp(Selected.CorrectOptionIndex, 0, count - 1);
        }
        else if (Selected.Type == QuestionType.Coding)
        {
            NewText = Selected.Text;
            NewAnswerKey = Selected.AnswerKey ?? "";
            if (TestCases.Count == 0) AddTestCase();
            _isUpdatingTemplate = false;
        }
        else
        {
            NewText = Selected.Text;
            NewAnswerKey = Selected.AnswerKey;
            _isUpdatingTemplate = false;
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

        var q = new Question
        {
            Id = IsEditMode ? _editingQuestionId : 0,
            Type = NewType,
            Category = string.IsNullOrWhiteSpace(NewCategory) ? "Genel" : NewCategory.Trim(),
            ExpectedTimeComplexity = NewTimeComplexity.Trim(),
            ExpectedSpaceComplexity = NewSpaceComplexity.Trim(),
            ProvideStarterCode = NewType != QuestionType.Coding || NewProvideStarterCode,
            IsShared = NewIsShared,
        };

        if (NewType == QuestionType.MultipleChoice)
        {
            var (stem, optionMap) = ParseMultipleChoiceText(NewText);
            if (string.IsNullOrWhiteSpace(stem))
            {
                SetStatus("Lütfen şıkların üst kısmına soru metnini yazın.", true);
                return;
            }

            var options = new List<string>();
            for (int i = 0; i < SelectedOptionCount; i++)
            {
                char letter = (char)('A' + i);
                if (!optionMap.TryGetValue(i, out var optText) || string.IsNullOrWhiteSpace(optText))
                {
                    SetStatus($"Lütfen {letter}) şıkkını doldurun.", true);
                    return;
                }
                options.Add($"{letter}) {optText.Trim()}");
            }

            int correctIdx = Math.Clamp(SelectedCorrectOptionIndex, 0, options.Count - 1);
            q.Text = stem;
            q.Options = options;
            q.CorrectOptionIndex = correctIdx;
            q.AnswerKey = options[correctIdx];
        }
        else if (NewType == QuestionType.Classic)
        {
            if (string.IsNullOrWhiteSpace(NewText))
            {
                SetStatus("Lütfen soru metnini yazın.", true);
                return;
            }

            if (string.IsNullOrWhiteSpace(NewAnswerKey))
            {
                SetStatus("Klasik soru için cevap anahtarı metnini girmelisiniz.", true);
                return;
            }

            q.Text = NewText.Trim();
            q.AnswerKey = NewAnswerKey.Trim();
        }
        else if (NewType == QuestionType.Coding)
        {
            if (string.IsNullOrWhiteSpace(NewText))
            {
                SetStatus("Lütfen soru metnini yazın.", true);
                return;
            }

            if (TestCases.Count == 0)
            {
                SetStatus("Kodlama sorusu için en az bir test senaryosu ekleyin.", true);
                return;
            }

            var emptyOutput = TestCases.FirstOrDefault(t => string.IsNullOrWhiteSpace(t.ExpectedOutput));
            if (emptyOutput != null)
            {
                SetStatus($"Test {emptyOutput.Number} için beklenen çıktıyı yazın.", true);
                return;
            }

            if (string.IsNullOrWhiteSpace(NewTimeComplexity) || string.IsNullOrWhiteSpace(NewSpaceComplexity))
            {
                SetStatus("Beklenen zaman ve yer karmaşıklığını seçin.", true);
                return;
            }

            q.Text = NewText.Trim();
            q.AnswerKey = string.IsNullOrWhiteSpace(NewAnswerKey) ? "" : NewAnswerKey.Trim();
            q.TestCases = TestCases
                .Select(t => new TestCase { Input = t.Input ?? "", ExpectedOutput = t.ExpectedOutput.TrimEnd() })
                .ToList();
        }
        else
        {
            // Kodlama dışı sorularda karmaşıklık alanları kullanılmaz
            q.ExpectedTimeComplexity = "";
            q.ExpectedSpaceComplexity = "";
        }

        try
        {
            string typeLabel = QuestionTypeToTurkishConverter.ToTurkish(q.Type);
            if (IsEditMode)
            {
                _repo.Update(q);
                AppServices.Logs.Log($"Soru güncellendi: [ID: {q.Id}, Tür: {typeLabel}, Kategori: {q.Category}]");
                SetStatus("Soru başarıyla güncellendi.", false);
            }
            else
            {
                _repo.Add(q);
                AppServices.Logs.Log($"Soru eklendi: [ID: {q.Id}, Tür: {typeLabel}, Kategori: {q.Category}, {(q.IsShared ? "Havuzda" : "Yalnızca ekleyen")}]");
                SetStatus(q.IsShared ? "Soru kaydedildi ve soru havuzuna eklendi: tüm eğitmenler görebilir." : "Soru kaydedildi (yalnızca siz görebilirsiniz).", false);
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
        if (BlockIfOthers(questionToDelete, "silebilir")) return;

        var result = MessageBox.Show(
            $"Seçilen soru silinecektir:\n\n\"{questionToDelete.Text}\"\n\nOnaylıyor musunuz?",
            "Soru Silme Onayı",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            _repo.Delete(questionToDelete.Id);
            AppServices.Logs.Log($"Soru silindi: [ID: {questionToDelete.Id}, Tür: {QuestionTypeToTurkishConverter.ToTurkish(questionToDelete.Type)}, Kategori: {questionToDelete.Category}]");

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
        _isUpdatingTemplate = true;
        NewText = "";
        NewOptions = "";
        NewCorrectNumber = 1;
        SelectedCorrectOptionIndex = 0;
        NewTimeComplexity = "";
        NewSpaceComplexity = "";
        NewProvideStarterCode = true;
        NewIsShared = false;
        NewAnswerKey = "";
        TestCases.Clear();
        if (IsCoding) AddTestCase();
        _isUpdatingTemplate = false;

        if (IsMultipleChoice)
        {
            ApplyMultipleChoiceTemplateToText();
            RefreshAnswerChoiceOptions();
        }
    }

    private void SetStatus(string message, bool isError)
    {
        Status = message;
        IsErrorStatus = isError;
    }
}

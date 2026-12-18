using System.Collections.ObjectModel;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;

namespace ProgLab.ViewModels.Instructor;

public sealed class PickerOptionPreview
{
    public string Letter { get; init; } = "";
    public string Text { get; init; } = "";
    public bool IsCorrect { get; init; }
}

public sealed class PickerTestCasePreview
{
    public int Index { get; init; }
    public string InputText { get; init; } = "";
    public string ExpectedOutputText { get; init; } = "";
}

/// <summary>
/// Soru seçici penceresindeki tek bir soru satırı ve sağ önizleme verisi.
/// Ana formun verilerini bozmamak için diyalog içinde kopya durum üzerinde çalışır.
/// </summary>
public sealed class PickerQuestionItem : ObservableObject
{
    private bool _isSelected;
    private double _points;

    public Question Question { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (Set(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(ToggleSelectLabel));
            }
        }
    }

    public double Points
    {
        get => _points;
        set
        {
            if (Set(ref _points, value))
            {
                OnPropertyChanged(nameof(PointsBadgeText));
            }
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

    public string CategoryDisplay => string.IsNullOrWhiteSpace(Question.Category) ? "Genel" : Question.Category.Trim();
    public string SourceText => Question.SourceText;
    public bool HasSourceText => !string.IsNullOrWhiteSpace(SourceText);

    public string SummaryText
    {
        get
        {
            string raw = (Question.Text ?? "").Replace("\r\n", " ").Replace("\n", " ").Trim();
            while (raw.Contains("  ", StringComparison.Ordinal))
                raw = raw.Replace("  ", " ", StringComparison.Ordinal);
            return raw.Length > 130 ? raw[..127] + "..." : raw;
        }
    }

    public string FullText => string.IsNullOrWhiteSpace(Question.Text) ? "(Soru metni yok)" : Question.Text.Trim();
    public string PointsBadgeText => $"{Points:0.#} Puan";
    public string ToggleSelectLabel => IsSelected ? "✓ Seçili (Sınavdan Çıkar)" : "+ Sınava Ekle";

    public bool IsMultipleChoice => Question.Type == QuestionType.MultipleChoice;
    public bool IsClassic => Question.Type == QuestionType.Classic;
    public bool IsCoding => Question.Type == QuestionType.Coding;

    public List<PickerOptionPreview> OptionsPreview { get; }
    public List<PickerTestCasePreview> TestCasesPreview { get; }
    public bool HasTestCases => TestCasesPreview.Count > 0;
    public bool HasNoTestCases => TestCasesPreview.Count == 0;
    public string TestCaseCountText => $"{TestCasesPreview.Count} Test Senaryosu";

    public string ExpectedTimeDisplay => string.IsNullOrWhiteSpace(Question.ExpectedTimeComplexity)
        ? "Belirtilmedi"
        : Question.ExpectedTimeComplexity.Trim();

    public string ExpectedSpaceDisplay => string.IsNullOrWhiteSpace(Question.ExpectedSpaceComplexity)
        ? "Belirtilmedi"
        : Question.ExpectedSpaceComplexity.Trim();

    public string StarterCodeModeText => Question.ProvideStarterCode
        ? "Başlangıç C şablonu verilir"
        : "Boş kod editörü ile başlar";

    public string AnswerKeyDisplay => string.IsNullOrWhiteSpace(Question.AnswerKey)
        ? "Cevap anahtarı belirtilmemiş."
        : Question.AnswerKey.Trim();

    public bool HasReferenceSolution => IsCoding && !string.IsNullOrWhiteSpace(Question.AnswerKey);

    public PickerQuestionItem(Question question, bool isSelected, double points)
    {
        Question = question;
        _isSelected = isSelected;
        _points = points > 0 ? points : 10;

        OptionsPreview = new List<PickerOptionPreview>();
        if (question.Options != null)
        {
            for (int i = 0; i < question.Options.Count; i++)
            {
                char letter = (char)('A' + i);
                string raw = (question.Options[i] ?? "").Trim();
                if (raw.StartsWith($"{letter})", StringComparison.OrdinalIgnoreCase) ||
                    raw.StartsWith($"{letter}.", StringComparison.OrdinalIgnoreCase))
                {
                    raw = raw[2..].Trim();
                }

                OptionsPreview.Add(new PickerOptionPreview
                {
                    Letter = $"{letter})",
                    Text = raw,
                    IsCorrect = question.CorrectOptionIndex >= 0 && i == question.CorrectOptionIndex
                });
            }
        }

        TestCasesPreview = new List<PickerTestCasePreview>();
        if (question.TestCases != null)
        {
            for (int i = 0; i < question.TestCases.Count; i++)
            {
                var tc = question.TestCases[i];
                TestCasesPreview.Add(new PickerTestCasePreview
                {
                    Index = i + 1,
                    InputText = string.IsNullOrEmpty(tc.Input) ? "(Girdi yok)" : tc.Input.TrimEnd(),
                    ExpectedOutputText = string.IsNullOrEmpty(tc.ExpectedOutput) ? "(Çıktı yok)" : tc.ExpectedOutput.TrimEnd()
                });
            }
        }
    }
}

/// <summary>
/// Master-Detail geniş soru seçici penceresinin ViewModel'i:
/// arama, tür/kategori/sadece-seçilenler filtreleri, eşit puanlama ve canlı önizleme yönetir.
/// </summary>
public sealed class QuestionPickerViewModel : ObservableObject
{
    public const string AllTypesLabel = "Tümü";
    public const string AllCategoriesLabel = "Tüm Kategoriler";

    public List<PickerQuestionItem> AllItems { get; }
    public ObservableCollection<PickerQuestionItem> FilteredItems { get; } = new();

    public string[] FilterTypes { get; } = { AllTypesLabel, "Çoktan Seçmeli", "Kodlama", "Klasik" };
    public ObservableCollection<string> FilterCategories { get; } = new();

    private string _searchText = "";
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value))
            {
                OnPropertyChanged(nameof(HasSearchText));
                ApplyFilter();
            }
        }
    }

    public bool HasSearchText => !string.IsNullOrEmpty(SearchText);

    private string _selectedFilterType = AllTypesLabel;
    public string SelectedFilterType
    {
        get => _selectedFilterType;
        set
        {
            if (Set(ref _selectedFilterType, value))
                ApplyFilter();
        }
    }

    private string _selectedFilterCategory = AllCategoriesLabel;
    public string SelectedFilterCategory
    {
        get => _selectedFilterCategory;
        set
        {
            if (Set(ref _selectedFilterCategory, value))
                ApplyFilter();
        }
    }

    private bool _showOnlySelected;
    public bool ShowOnlySelected
    {
        get => _showOnlySelected;
        set
        {
            if (Set(ref _showOnlySelected, value))
                ApplyFilter();
        }
    }

    private PickerQuestionItem? _activeItem;
    public PickerQuestionItem? ActiveItem
    {
        get => _activeItem;
        set
        {
            if (Set(ref _activeItem, value))
            {
                OnPropertyChanged(nameof(HasActiveItem));
                OnPropertyChanged(nameof(HasNoActiveItem));
            }
        }
    }

    public bool HasActiveItem => ActiveItem != null;
    public bool HasNoActiveItem => ActiveItem == null;
    public bool HasNoFilteredItems => FilteredItems.Count == 0;

    public int TotalCount => AllItems.Count;
    public int FilteredCount => FilteredItems.Count;
    public int SelectedCount => AllItems.Count(x => x.IsSelected);
    public double TotalSelectedPoints => Math.Round(AllItems.Where(x => x.IsSelected).Sum(x => x.Points), 1);

    public string LiveCounterText => $"Seçilen: {SelectedCount} soru  |  Toplam: {TotalSelectedPoints:0.#} Puan";
    public string FilteredCountText => $"Gösterilen: {FilteredCount} / {TotalCount} soru";
    public string ConfirmButtonText => $"Seçimi Onayla ({SelectedCount} Soru)";

    public string PointsStatusText
    {
        get
        {
            if (SelectedCount == 0) return "Henüz soru seçilmedi";
            if (Math.Abs(TotalSelectedPoints - 100.0) < 0.05) return "✓ Tam 100 Puan";
            return TotalSelectedPoints < 100.0
                ? $"⚠ {Math.Round(100.0 - TotalSelectedPoints, 1):0.#} Puan Eksik"
                : $"⚠ {Math.Round(TotalSelectedPoints - 100.0, 1):0.#} Puan Fazla";
        }
    }

    public string PointsStatusBackground
    {
        get
        {
            if (SelectedCount == 0) return "#E2E8F0";
            if (Math.Abs(TotalSelectedPoints - 100.0) < 0.05) return "#DCFCE7";
            return TotalSelectedPoints < 100.0 ? "#FEF3C7" : "#FEE2E2";
        }
    }

    public string PointsStatusForeground
    {
        get
        {
            if (SelectedCount == 0) return "#475569";
            if (Math.Abs(TotalSelectedPoints - 100.0) < 0.05) return "#15803D";
            return TotalSelectedPoints < 100.0 ? "#B45309" : "#B91C1C";
        }
    }

    private bool _isTypeScoringPopupOpen;
    public bool IsTypeScoringPopupOpen
    {
        get => _isTypeScoringPopupOpen;
        set => Set(ref _isTypeScoringPopupOpen, value);
    }

    private double _bulkMcPoints = 10;
    public double BulkMcPoints
    {
        get => _bulkMcPoints;
        set
        {
            if (Set(ref _bulkMcPoints, value))
                OnPropertyChanged(nameof(BulkTypePreviewTotalText));
        }
    }

    private double _bulkCodingPoints = 25;
    public double BulkCodingPoints
    {
        get => _bulkCodingPoints;
        set
        {
            if (Set(ref _bulkCodingPoints, value))
                OnPropertyChanged(nameof(BulkTypePreviewTotalText));
        }
    }

    private double _bulkClassicPoints = 15;
    public double BulkClassicPoints
    {
        get => _bulkClassicPoints;
        set
        {
            if (Set(ref _bulkClassicPoints, value))
                OnPropertyChanged(nameof(BulkTypePreviewTotalText));
        }
    }

    public int SelectedMcCount => AllItems.Count(x => x.IsSelected && x.Question.Type == QuestionType.MultipleChoice);
    public int SelectedCodingCount => AllItems.Count(x => x.IsSelected && x.Question.Type == QuestionType.Coding);
    public int SelectedClassicCount => AllItems.Count(x => x.IsSelected && x.Question.Type == QuestionType.Classic);

    public string BulkTypePreviewTotalText
    {
        get
        {
            double mc = Math.Max(0, BulkMcPoints);
            double coding = Math.Max(0, BulkCodingPoints);
            double classic = Math.Max(0, BulkClassicPoints);
            double projected = Math.Round(SelectedMcCount * mc + SelectedCodingCount * coding + SelectedClassicCount * classic, 1);
            return $"Seçili {SelectedCount} soruya uygulanınca toplam: {projected:0.#} Puan";
        }
    }

    public ICommand DistributeEqualPointsCommand { get; }
    public ICommand ScaleToHundredCommand { get; }
    public ICommand ApplyTypePointsCommand { get; }
    public ICommand CloseTypeScoringPopupCommand { get; }
    public ICommand SelectFilteredCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand ClearSearchCommand { get; }
    public ICommand ToggleActiveItemSelectionCommand { get; }

    public QuestionPickerViewModel(IEnumerable<SelectableQuestion> sourceChoices)
    {
        AllItems = new List<PickerQuestionItem>();

        foreach (var choice in sourceChoices)
        {
            var item = new PickerQuestionItem(choice.Question, choice.IsSelected, choice.Points);
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(PickerQuestionItem.IsSelected) or nameof(PickerQuestionItem.Points))
                {
                    NotifySummaryProperties();
                    if (e.PropertyName == nameof(PickerQuestionItem.IsSelected) && ShowOnlySelected && !item.IsSelected)
                    {
                        ApplyFilter();
                    }
                }
            };
            AllItems.Add(item);
        }

        FilterCategories.Add(AllCategoriesLabel);
        foreach (var category in AllItems
            .Select(i => i.CategoryDisplay)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase))
        {
            FilterCategories.Add(category);
        }

        DistributeEqualPointsCommand = new RelayCommand(DistributeEqualPoints);
        ScaleToHundredCommand = new RelayCommand(ScaleToHundred);
        ApplyTypePointsCommand = new RelayCommand(ApplyTypeBasedPoints);
        CloseTypeScoringPopupCommand = new RelayCommand(() => IsTypeScoringPopupOpen = false);
        SelectFilteredCommand = new RelayCommand(SelectFiltered);
        ClearSelectionCommand = new RelayCommand(ClearSelection);
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
        ToggleActiveItemSelectionCommand = new RelayCommand(() =>
        {
            if (ActiveItem != null)
                ActiveItem.IsSelected = !ActiveItem.IsSelected;
        });

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var previousActive = ActiveItem;
        IEnumerable<PickerQuestionItem> query = AllItems;

        var targetType = QuestionTypeToTurkishConverter.FromTurkishFilter(SelectedFilterType);
        if (targetType.HasValue)
            query = query.Where(i => i.Question.Type == targetType.Value);

        if (!string.IsNullOrWhiteSpace(SelectedFilterCategory) && SelectedFilterCategory != AllCategoriesLabel)
            query = query.Where(i => string.Equals(i.CategoryDisplay, SelectedFilterCategory, StringComparison.CurrentCultureIgnoreCase));

        if (ShowOnlySelected)
            query = query.Where(i => i.IsSelected);

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            string search = SearchText.Trim();
            query = query.Where(i =>
                (i.Question.Text ?? "").Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.CategoryDisplay.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.TypeLabel.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (i.Question.AnswerKey ?? "").Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (i.Question.ExpectedTimeComplexity ?? "").Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (i.Question.ExpectedSpaceComplexity ?? "").Contains(search, StringComparison.OrdinalIgnoreCase) ||
                (i.Question.OwnerName ?? "").Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        FilteredItems.Clear();
        foreach (var item in query)
            FilteredItems.Add(item);

        ActiveItem = previousActive != null && FilteredItems.Contains(previousActive)
            ? previousActive
            : FilteredItems.FirstOrDefault();

        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(FilteredCountText));
        OnPropertyChanged(nameof(HasNoFilteredItems));
    }

    /// <summary>
    /// Seçili soru sayısı kaç olursa olsun toplam puanı tam 100 yapar:
    /// tam bölünmeyen durumlarda kalan puanı ilk sorulara 1'er puan ekleyerek dağıtır.
    /// </summary>
    private void DistributeEqualPoints()
    {
        var selected = AllItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        int count = selected.Count;
        if (count <= 100)
        {
            int basePoints = 100 / count;
            int remainder = 100 % count;
            for (int i = 0; i < count; i++)
                selected[i].Points = basePoints + (i < remainder ? 1 : 0);
        }
        else
        {
            // 100'den fazla soru seçildiyse her soruya >0 puan düşmesi için 0.1 hassasiyette dağıt
            int baseTenths = 1000 / count;
            int remTenths = 1000 % count;
            for (int i = 0; i < count; i++)
                selected[i].Points = Math.Round((baseTenths + (i < remTenths ? 1 : 0)) / 10.0, 1);
        }

        NotifySummaryProperties();
    }

    /// <summary>
    /// Mevcut soru puanlarının oranlarını koruyarak toplamı tam 100 puana ölçekler (En Büyük Kalan yöntemi).
    /// </summary>
    private void ScaleToHundred()
    {
        var selected = AllItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0)
            return;

        double currentTotal = selected.Sum(i => Math.Max(0, i.Points));
        if (currentTotal <= 0)
        {
            DistributeEqualPoints();
            return;
        }

        int count = selected.Count;
        int[] tenths = new int[count];
        double[] remainders = new double[count];
        int sumTenths = 0;

        for (int i = 0; i < count; i++)
        {
            double rawTenths = (Math.Max(0, selected[i].Points) / currentTotal) * 1000.0;
            int floored = (int)Math.Floor(rawTenths);
            if (selected[i].Points > 0 && floored == 0)
                floored = 1;

            tenths[i] = floored;
            remainders[i] = rawTenths - floored;
            sumTenths += floored;
        }

        int diff = 1000 - sumTenths;
        if (diff > 0)
        {
            var order = Enumerable.Range(0, count)
                .OrderByDescending(i => remainders[i])
                .ThenBy(i => i)
                .ToList();
            for (int k = 0; k < diff; k++)
                tenths[order[k % count]]++;
        }
        else if (diff < 0)
        {
            int excess = -diff;
            var order = Enumerable.Range(0, count)
                .OrderByDescending(i => tenths[i])
                .ThenBy(i => remainders[i])
                .ToList();
            for (int k = 0; k < excess; k++)
            {
                int idx = order[k % count];
                if (tenths[idx] > 1)
                    tenths[idx]--;
            }
        }

        for (int i = 0; i < count; i++)
            selected[i].Points = Math.Round(tenths[i] / 10.0, 1);

        NotifySummaryProperties();
    }

    /// <summary>Seçili tüm soruların puanını soru türüne (Çoktan Seçmeli, Kodlama, Klasik) göre toplu günceller.</summary>
    private void ApplyTypeBasedPoints()
    {
        foreach (var item in AllItems.Where(i => i.IsSelected))
        {
            double target = item.Question.Type switch
            {
                QuestionType.MultipleChoice => BulkMcPoints,
                QuestionType.Coding => BulkCodingPoints,
                QuestionType.Classic => BulkClassicPoints,
                _ => item.Points
            };

            if (target > 0)
                item.Points = Math.Round(target, 1);
        }

        IsTypeScoringPopupOpen = false;
        NotifySummaryProperties();
    }

    private void SelectFiltered()
    {
        foreach (var item in FilteredItems)
            item.IsSelected = true;

        NotifySummaryProperties();
    }

    private void ClearSelection()
    {
        foreach (var item in AllItems)
            item.IsSelected = false;

        if (ShowOnlySelected)
            ApplyFilter();

        NotifySummaryProperties();
    }

    private void NotifySummaryProperties()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedMcCount));
        OnPropertyChanged(nameof(SelectedCodingCount));
        OnPropertyChanged(nameof(SelectedClassicCount));
        OnPropertyChanged(nameof(TotalSelectedPoints));
        OnPropertyChanged(nameof(LiveCounterText));
        OnPropertyChanged(nameof(ConfirmButtonText));
        OnPropertyChanged(nameof(PointsStatusText));
        OnPropertyChanged(nameof(PointsStatusBackground));
        OnPropertyChanged(nameof(PointsStatusForeground));
        OnPropertyChanged(nameof(BulkTypePreviewTotalText));
    }
}

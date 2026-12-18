using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>
/// Yöneticinin soru yönetimi ekranı: bütün eğitmenlerin soruları (havuzdakiler dahil) tek listede; eksik
/// (puanlanamayan) sorular tek tıkla seçilip silinebilir. Silme işlemi sınavlarda kullanılan soruları da kaldırır.
/// </summary>
public class AdminQuestionsViewModel : ObservableObject
{
    private readonly List<AdminQuestionRow> _all = new();

    public ObservableCollection<AdminQuestionRow> Rows { get; } = new();

    public const string AllTypes = "Tüm Türler";
    public string[] Types { get; } = { AllTypes, "Çoktan Seçmeli", "Klasik", "Kodlama" };

    private string _selectedType = AllTypes;
    public string SelectedType { get => _selectedType; set { if (Set(ref _selectedType, value)) ApplyFilter(); } }

    public const string AllOwners = "Tüm Eğitmenler";
    public ObservableCollection<string> Owners { get; } = new();

    private string _selectedOwner = AllOwners;
    public string SelectedOwner { get => _selectedOwner; set { if (Set(ref _selectedOwner, value)) ApplyFilter(); } }

    public const string AllProblems = "Tümü";
    public const string AnyProblem = "Tüm eksik sorular";
    public const string NoProblem = "Eksiği olmayanlar";
    /// <summary>Eksiklik filtresi: puanlanamayan soruları türüne göre ayırır.</summary>
    public string[] Problems { get; } =
    {
        AllProblems, AnyProblem,
        AdminQuestionRow.MissingKey, AdminQuestionRow.MissingCorrectOption, AdminQuestionRow.MissingTests,
        NoProblem
    };

    private string _selectedProblem = AllProblems;
    public string SelectedProblem { get => _selectedProblem; set { if (Set(ref _selectedProblem, value)) ApplyFilter(); } }

    private string _searchText = "";
    public string SearchText { get => _searchText; set { if (Set(ref _searchText, value)) ApplyFilter(); } }

    private string _status = "";
    public string Status { get => _status; private set => Set(ref _status, value); }

    public string Summary
    {
        get
        {
            int incomplete = _all.Count(r => r.IsIncomplete);
            int selected = _all.Count(r => r.IsChecked);
            return $"Toplam {_all.Count} soru · {incomplete} eksik · Gösterilen {Rows.Count} · Seçili {selected}";
        }
    }

    public ICommand RefreshCommand { get; }
    public ICommand SelectIncompleteCommand { get; }
    public ICommand SelectVisibleCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand DeleteSelectedCommand { get; }

    public AdminQuestionsViewModel()
    {
        if (!AppServices.IsAdmin)
            throw new UnauthorizedAccessException("Soru Yönetimi ekranına yalnızca yönetici erişebilir.");

        RefreshCommand = new RelayCommand(Reload);
        SelectIncompleteCommand = new RelayCommand(() => SetChecked(_all.Where(r => r.IsIncomplete), true));
        SelectVisibleCommand = new RelayCommand(() => SetChecked(Rows, true));
        ClearSelectionCommand = new RelayCommand(() => SetChecked(_all, false));
        DeleteSelectedCommand = new RelayCommand(DeleteSelected);
        Reload();
    }

    private void Reload()
    {
        foreach (var r in _all) r.PropertyChanged -= OnRowChanged;
        _all.Clear();
        try
        {
            _all.AddRange(AdminQuestionService.ListAll());
        }
        catch (Exception ex)
        {
            Status = $"Sorular okunamadı: {ex.Message}";
        }
        foreach (var r in _all) r.PropertyChanged += OnRowChanged;

        string previous = _selectedOwner;
        Owners.Clear();
        Owners.Add(AllOwners);
        foreach (var o in _all.Select(r => r.Owner).Distinct().OrderBy(o => o, StringComparer.CurrentCulture))
            Owners.Add(o);
        _selectedOwner = Owners.Contains(previous) ? previous : AllOwners;
        OnPropertyChanged(nameof(SelectedOwner));

        ApplyFilter();
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AdminQuestionRow.IsChecked))
            OnPropertyChanged(nameof(Summary));
    }

    private void ApplyFilter()
    {
        IEnumerable<AdminQuestionRow> q = _all;
        if (SelectedType != AllTypes) q = q.Where(r => r.TypeLabel == SelectedType);
        if (SelectedOwner != AllOwners) q = q.Where(r => r.Owner == SelectedOwner);
        q = SelectedProblem switch
        {
            AllProblems => q,
            AnyProblem => q.Where(r => r.IsIncomplete),
            NoProblem => q.Where(r => !r.IsIncomplete),
            _ => q.Where(r => r.Problem == SelectedProblem)
        };
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            string s = SearchText.Trim();
            q = q.Where(r => r.Text.Contains(s, StringComparison.CurrentCultureIgnoreCase) ||
                             r.Category.Contains(s, StringComparison.CurrentCultureIgnoreCase) ||
                             r.ExamTitles.Contains(s, StringComparison.CurrentCultureIgnoreCase) ||
                             r.Id.ToString() == s);
        }

        Rows.Clear();
        foreach (var r in q) Rows.Add(r);
        OnPropertyChanged(nameof(Summary));
    }

    private void SetChecked(IEnumerable<AdminQuestionRow> rows, bool value)
    {
        foreach (var r in rows.ToList()) r.IsChecked = value;
        OnPropertyChanged(nameof(Summary));
    }

    private void DeleteSelected()
    {
        var selected = _all.Where(r => r.IsChecked).ToList();
        if (selected.Count == 0)
        {
            Status = "Önce silinecek soruları işaretleyin (ör. \"Eksikleri Seç\" veya eksiklik filtresi + \"Görünenleri Seç\").";
            return;
        }

        int exams = selected.Sum(r => r.ExamCount), answers = selected.Sum(r => r.AnswerCount);
        int shared = selected.Count(r => r.IsShared);
        string list = string.Join("\n", selected.Take(8).Select(r => $"• #{r.Id} {r.TypeLabel}: {Shorten(r.Text, 60)}"));
        if (selected.Count > 8) list += $"\n• … ve {selected.Count - 8} soru daha";

        var answer = MessageBox.Show(
            $"{selected.Count} soru kalıcı olarak silinecek{(shared > 0 ? $" ({shared} tanesi ortak havuzda)" : "")}:\n\n{list}\n\n" +
            (exams > 0
                ? $"Bu sorular sınavlarda {exams} yerde kullanılıyor. Sınavlardan çıkarılacak ve bu sorulara verilmiş {answers} öğrenci cevabı silinecek; " +
                  "etkilenen sınavların puanları kalan sorulara göre yeniden hesaplanacak.\n\n"
                : "") +
            "Silmeden önce veritabanının yedeği otomatik alınır. Devam edilsin mi?",
            "Soruları Sil", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            var result = AdminQuestionService.Delete(selected.Select(r => r.Id).ToList());
            int rescored = AdminQuestionService.Rescore(result.AffectedExamIds);
            AppServices.Logs.Log(
                $"Yönetici soru sildi: {result.Questions} soru [ID: {string.Join(", ", selected.Select(r => r.Id))}], " +
                $"{result.ExamLinks} sınav bağlantısı, {result.Answers} öğrenci cevabı; {rescored} gönderimin puanı güncellendi. Yedek: {result.BackupPath}");
            Status = $"{result.Questions} soru silindi; {result.Answers} cevap kaldırıldı, {rescored} gönderimin puanı güncellendi. Yedek: {result.BackupPath}";
            Reload();
        }
        catch (Exception ex)
        {
            Status = $"Silme yapılamadı, hiçbir şey değişmedi: {ex.Message}";
        }
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}

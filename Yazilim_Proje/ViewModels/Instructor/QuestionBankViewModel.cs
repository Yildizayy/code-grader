using System.Collections.ObjectModel;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

// KİŞİ 3: Soru bankası. TODO(Kişi 3): düzenleme, kategori filtresi, test senaryosu ekleme (final).
public class QuestionBankViewModel : ObservableObject
{
    private readonly IQuestionRepository _repo = AppServices.Questions;

    public ObservableCollection<Question> Questions { get; } = new();
    public QuestionType[] Types { get; } = Enum.GetValues<QuestionType>();

    private Question? _selected;
    public Question? Selected { get => _selected; set => Set(ref _selected, value); }

    // Yeni soru formu
    public QuestionType NewType { get; set; } = QuestionType.MultipleChoice;
    public string NewCategory { get; set; } = "";
    public string NewText { get; set; } = "";
    public string NewOptions { get; set; } = "";       // her satıra bir şık
    public int NewCorrectNumber { get; set; } = 1;     // 1'den başlar
    public string NewTimeComplexity { get; set; } = "";
    public string NewSpaceComplexity { get; set; } = "";

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    public ICommand AddCommand { get; }
    public ICommand DeleteCommand { get; }

    public QuestionBankViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Soru Bankasına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        AddCommand = new RelayCommand(Add);
        DeleteCommand = new RelayCommand(Delete);
        Reload();
    }

    private void Reload()
    {
        Questions.Clear();
        foreach (var q in _repo.GetAll()) Questions.Add(q);
    }

    private void Add()
    {
        if (string.IsNullOrWhiteSpace(NewText)) { Status = "Soru metni boş olamaz."; return; }

        var q = new Question
        {
            Type = NewType,
            Category = NewCategory,
            Text = NewText,
            ExpectedTimeComplexity = NewTimeComplexity,
            ExpectedSpaceComplexity = NewSpaceComplexity,
        };
        if (NewType == QuestionType.MultipleChoice)
        {
            q.Options = NewOptions.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (q.Options.Count < 2) { Status = "En az 2 şık girin (her satıra bir şık)."; return; }
            q.CorrectOptionIndex = Math.Clamp(NewCorrectNumber - 1, 0, q.Options.Count - 1);
        }
        _repo.Add(q);
        AppServices.Logs.Log($"Soru eklendi: [ID: {q.Id}, Tip: {q.Type}, Kategori: {q.Category}] {q.Text}");
        Reload();
        Status = "Soru eklendi.";
    }

    private void Delete()
    {
        if (Selected == null) { Status = "Önce listeden bir soru seçin."; return; }
        var id = Selected.Id;
        var text = Selected.Text;
        _repo.Delete(id);
        AppServices.Logs.Log($"Soru silindi: [ID: {id}] {text}");
        Reload();
        Status = "Soru silindi.";
    }
}

using System.Collections.ObjectModel;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

public class SelectableQuestion : ObservableObject
{
    private bool _isSelected;
    public Question Question { get; }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public SelectableQuestion(Question q) => Question = q;
}

// KİŞİ 3: Sınav oluşturma + dağıtma. TODO(Kişi 3): puan ağırlıkları ekranı (final).
// Dağıtım için KİŞİ 2'nin INetworkServer'ı kullanılır.
public class ExamManagerViewModel : ObservableObject
{
    public ObservableCollection<Exam> Exams { get; } = new();
    public ObservableCollection<SelectableQuestion> Choices { get; } = new();

    public string NewTitle { get; set; } = "";
    public int NewDuration { get; set; } = 30;

    private Exam? _selected;
    public Exam? Selected { get => _selected; set => Set(ref _selected, value); }

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    public ICommand CreateCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand BroadcastCommand { get; }

    public ExamManagerViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Sınav Yöneticisine erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        CreateCommand = new RelayCommand(Create);
        DeleteCommand = new RelayCommand(Delete);
        BroadcastCommand = new RelayCommand(async () => await BroadcastAsync());
        foreach (var q in AppServices.Questions.GetAll()) Choices.Add(new SelectableQuestion(q));
        Reload();
    }

    private void Reload()
    {
        Exams.Clear();
        foreach (var e in AppServices.Exams.GetAll()) Exams.Add(e);
    }

    private void Create()
    {
        var ids = Choices.Where(c => c.IsSelected).Select(c => c.Question.Id).ToList();
        if (string.IsNullOrWhiteSpace(NewTitle) || ids.Count == 0)
        {
            Status = "Başlık girin ve en az bir soru seçin.";
            return;
        }
        var exam = new Exam { Title = NewTitle, DurationMinutes = Math.Max(1, NewDuration), QuestionIds = ids };
        AppServices.Exams.Add(exam);
        AppServices.Logs.Log($"Sınav oluşturuldu: [ID: {exam.Id}] '{exam.Title}' (Süre: {exam.DurationMinutes} dk, Soru sayısı: {ids.Count})");
        Reload();
        Status = "Sınav oluşturuldu.";
    }

    private void Delete()
    {
        if (Selected == null) { Status = "Önce bir sınav seçin."; return; }
        var id = Selected.Id;
        var title = Selected.Title;
        AppServices.Exams.Delete(id);
        AppServices.Logs.Log($"Sınav silindi: [ID: {id}] '{title}'");
        Reload();
        Status = "Sınav silindi.";
    }

    private async Task BroadcastAsync()
    {
        if (Selected == null) { Status = "Önce bir sınav seçin."; return; }
        await AppServices.Server.BroadcastExamAsync(Selected);
        AppServices.Logs.Log($"Sınav dağıtıldı: [ID: {Selected.Id}] '{Selected.Title}' ({Selected.QuestionIds.Count} soru, {Selected.DurationMinutes} dk)");
        Status = $"'{Selected.Title}' öğrencilere gönderildi (prototipte sahte).";
    }
}

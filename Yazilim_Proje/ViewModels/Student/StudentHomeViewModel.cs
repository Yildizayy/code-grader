using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Student;

/// <summary>
/// Kişi 4: Öğrenci Bekleme ve Sınav Seçim Ekranı ViewModel Mantığı.
/// </summary>
public class StudentHomeViewModel : ObservableObject
{
    private readonly Action<ObservableObject> _navigate;

    // ExamViewModel ile birebir aynı salt okunur get-only yapısı
    public string StudentFullName => AppServices.CurrentUser?.FullName ?? "Öğrenci";

    public ObservableCollection<Exam> ActiveExams { get; } = new();

    private Exam? _selectedExam;
    public Exam? SelectedExam
    {
        get => _selectedExam;
        set => Set(ref _selectedExam, value);
    }

    public ICommand StartExamCommand { get; }

    public StudentHomeViewModel(Action<ObservableObject> navigate)
    {
        _navigate = navigate;

        StartExamCommand = new RelayCommand(param =>
        {
            if (param is Exam exam)
            {
                StartExam(exam);
            }
        });

        LoadExams();
    }

    private void LoadExams()
    {
        ActiveExams.Clear();

        // DistinctBy ile aynı ID'deki sınavların ekranda birikmesi engellendi
        var allExams = AppServices.Exams.GetAll().DistinctBy(e => e.Id);
        foreach (var exam in allExams)
        {
            ActiveExams.Add(exam);
        }

        if (ActiveExams.Count > 0)
        {
            SelectedExam = ActiveExams[0];
        }
    }

    private void StartExam(Exam exam)
    {
        var result = MessageBox.Show(
            $"'{exam.Title}' sınavına başlamak üzeresiniz.\n\n" +
            $"Sınav Süresi: {exam.DurationMinutes} Dakika\n" +
            $"Soru Sayısı: {exam.QuestionIds.Count}\n\n" +
            "Devam etmek ve sınavı başlatmak istiyor musunuz?",
            "Sınav Başlangıç Onayı",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.Yes)
        {
            var examVM = new ExamViewModel(exam, () =>
            {
                _navigate(new StudentHomeViewModel(_navigate));
            });

            _navigate(examVM);
        }
    }
}
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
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
    private readonly DispatcherTimer _pollTimer;
    private bool _isNavigatingToExam;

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
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Student)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Öğrenci ekranına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca öğrenciler erişebilir.");
        }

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
        StartCommand = new RelayCommand(p =>
        {
            if (p is Exam exam)
                TryStartExam(exam, isAutoTriggered: false);
        });

        RefreshPublishedExams();

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pollTimer.Tick += (_, _) => PollExams();
        _pollTimer.Start();
    }

    private void PollExams()
    {
        if (_isNavigatingToExam || AppServices.CurrentUser == null || AppServices.CurrentUser.Role != UserRole.Student)
        {
            _pollTimer.Stop();
            return;
        }

        RefreshPublishedExams();

        // Hoca tarafından başlatılması seçilmiş ve hoca "Başlat"a basmışsa sınavı otomatik başlat
        foreach (var exam in Exams)
        {
            if (exam.IsInstructorStarted && exam.IsStarted)
            {
                if (!HasStudentSubmitted(exam.Id) && exam.CalculateRemainingTime(DateTime.Now) > TimeSpan.Zero)
                {
                    TryStartExam(exam, isAutoTriggered: true);
                    break;
                }
            }
        }
    }

    private void RefreshPublishedExams()
    {
        var published = AppServices.Exams.GetAll().Where(e => e.IsPublished).ToList();

        bool changed = published.Count != Exams.Count;
        if (!changed)
        {
            for (int i = 0; i < published.Count; i++)
            {
                var a = published[i];
                var b = Exams[i];
                if (a.Id != b.Id ||
                    a.Title != b.Title ||
                    a.DurationMinutes != b.DurationMinutes ||
                    a.StartTime != b.StartTime ||
                    a.EndTime != b.EndTime ||
                    a.IsPublished != b.IsPublished ||
                    a.IsStarted != b.IsStarted ||
                    a.IsInstructorStarted != b.IsInstructorStarted ||
                    a.QuestionIds.Count != b.QuestionIds.Count)
                {
                    changed = true;
                    break;
                }
            }
        }

        if (changed)
        {
            Exams.Clear();
            foreach (var e in published)
                Exams.Add(e);
        }
    }

    private bool HasStudentSubmitted(int examId)
    {
        var user = AppServices.CurrentUser;
        if (user == null) return false;
        return AppServices.Submissions.GetByExam(examId).Any(s => s.StudentId == user.Id);
    }

    private void TryStartExam(Exam exam, bool isAutoTriggered)
    {
        if (_isNavigatingToExam) return;

        if (exam.IsInstructorStarted && !exam.IsStarted)
        {
            if (!isAutoTriggered)
            {
                MessageBox.Show(
                    "Bu sınav eğitmen tarafından başlatılacaktır. Lütfen eğitmenin sınavı başlatmasını bekleyin.",
                    "Sınav Bekleniyor",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            return;
        }

        if (HasStudentSubmitted(exam.Id))
        {
            if (!isAutoTriggered)
            {
                MessageBox.Show(
                    "Bu sınavı daha önce tamamladınız.",
                    "Sınav",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            return;
        }

        var now = DateTime.Now;
        if (!exam.IsStarted && TimeSpan.TryParse(exam.StartTime, out var startTs))
        {
            var startDt = now.Date.Add(startTs);
            if (now < startDt)
            {
                if (!isAutoTriggered)
                {
                    MessageBox.Show(
                        $"Sınav henüz başlamadı.\nBaşlangıç Saati: {exam.StartTime}",
                        "Sınav Zamanı",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                return;
            }
        }

        var remaining = exam.CalculateRemainingTime(now);
        if (remaining <= TimeSpan.Zero)
        {
            if (!isAutoTriggered)
            {
                MessageBox.Show(
                    $"Bu sınavın süresi ({exam.StartTime} - {exam.EndTime}) sona ermiştir.",
                    "Sınav Süresi Doldu",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return;
        }

        _isNavigatingToExam = true;
        _pollTimer.Stop();
        _navigate(new ExamViewModel(exam, () => _navigate(new StudentHomeViewModel(_navigate))));
    }
}

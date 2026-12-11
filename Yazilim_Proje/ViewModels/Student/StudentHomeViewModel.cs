using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Network;
using ProgLab.Services;

namespace ProgLab.ViewModels.Student;

/// <summary>
/// Kişi 4: Öğrenci Bekleme ve Sınav Seçim Ekranı ViewModel Mantığı.
/// TCP ağı üzerinden hocanın yayınladığı sınavlar canlı olarak dinlenir.
/// Hoca "Başlat"a bastığında butonu aktifleşir; sınav öğrenci butona tıkladığında başlar.
/// </summary>
public class StudentHomeViewModel : ObservableObject
{
    private readonly Action<ObservableObject> _navigate;
    private readonly DispatcherTimer _pollTimer;
    private bool _isNavigatingToExam;

    // ExamViewModel ile birebir aynı salt okunur get-only yapısı
    public string StudentFullName => AppServices.CurrentUser?.FullName ?? "Öğrenci";

    public ObservableCollection<Exam> Exams { get; } = new();
    public ObservableCollection<Exam> ActiveExams => Exams;

    private Exam? _selectedExam;
    public Exam? SelectedExam
    {
        get => _selectedExam;
        set => Set(ref _selectedExam, value);
    }

    // Ağ ve Sunucu Bağlantısı (Aynı ağdan hocaya bağlanabilmek için)
    private string _serverIp = AppServices.ServerIp;
    public string ServerIp
    {
        get => _serverIp;
        set
        {
            if (Set(ref _serverIp, value))
            {
                AppServices.ServerIp = value;
            }
        }
    }

    private bool _isConnected = AppServices.TcpClient.IsConnected;
    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            if (Set(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(ConnectionStatusText));
                OnPropertyChanged(nameof(ConnectionStatusColor));
            }
        }
    }

    public string ConnectionStatusText => IsConnected ? "Ağa Bağlandı" : "Bağlantı Yok";
    public string ConnectionStatusColor => IsConnected ? "#1E8A4F" : "#C73B3B";

    public ICommand StartCommand { get; }
    public ICommand StartExamCommand => StartCommand;
    public ICommand ConnectCommand { get; }

    public StudentHomeViewModel(Action<ObservableObject> navigate)
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Student)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Öğrenci ekranına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca öğrenciler erişebilir.");
        }

        _navigate = navigate;

        StartCommand = new RelayCommand(p =>
        {
            if (p is Exam exam)
                TryStartExam(exam);
        });

        ConnectCommand = new RelayCommand(async () => await ConnectToServerAsync(isManual: true));

        // TCP ağı üzerinden sınav dağıtımını dinle
        AppServices.Client.ExamReceived += OnExamReceivedFromNetwork;
        AppServices.TcpClient.ConnectionStateChanged += OnConnectionStateChanged;

        RefreshPublishedExams();

        // Arka planda sunucuya bağlanmayı dene
        _ = ConnectToServerAsync(isManual: false);

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pollTimer.Tick += (_, _) => PollExams();
        _pollTimer.Start();
    }

    private void OnConnectionStateChanged(bool connected)
    {
        System.Windows.Application.Current?.Dispatcher?.Invoke(() =>
        {
            IsConnected = connected;
        });
    }

    private async Task ConnectToServerAsync(bool isManual = false)
    {
        try
        {
            var (host, port) = TcpNetworkClient.ParseEndpoint(ServerIp, AppServices.DefaultPort);
            await AppServices.Client.ConnectAsync(host, port);
            IsConnected = AppServices.TcpClient.IsConnected;

            if (isManual && IsConnected)
            {
                MessageBox.Show(
                    $"Sunucuya ({host}:{port}) başarıyla bağlandı!\nÖğretmenin sınavı başlatması bekleniyor.",
                    "Bağlantı Başarılı",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            IsConnected = false;
            AppServices.Logs.Log($"Öğrenci sunucuya bağlanamadı ({ServerIp}): {ex.Message}");

            if (isManual)
            {
                MessageBox.Show(
                    $"Sunucuya ({ServerIp}) bağlanılamadı!\n\nHata: {ex.Message}\n\nLütfen kontrol edin:\n" +
                    "1. Öğretmenin ekranındaki IP adresini doğru yazdığınızdan emin olun.\n" +
                    "2. Bilgisayarların aynı Wi-Fi / Mobil Erişim Noktasına (Hotspot) bağlı olduğunu doğrulayın.\n" +
                    "3. Öğretmenin bilgisayarındaki Windows Güvenlik Duvarı'nın (Firewall) 5000 portuna izin verdiğinden emin olun.",
                    "Bağlantı Başarısız",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }

    /// <summary>
    /// TCP ağı üzerinden hocanın yayınladığı veya başlattığı sınav geldiğinde WPF UI listesine dahil edilir.
    /// </summary>
    private void OnExamReceivedFromNetwork(Exam exam)
    {
        // Gelen sınavı ve sorularını orijinal Id'lerini koruyarak yerel veritabanına senkronize et
        try
        {
            AppServices.Exams.Update(exam);
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Ağdan gelen sınav yerel önbelleğe kaydedilirken uyarı: {ex.Message}");
        }

        // WPF UI thread güncellemesi
        System.Windows.Application.Current?.Dispatcher?.Invoke(() =>
        {
            var existing = Exams.FirstOrDefault(e => e.Id == exam.Id);
            if (existing == null)
            {
                Exams.Add(exam);
                SelectedExam = exam;
            }
            else
            {
                if (exam.Questions != null && exam.Questions.Count > 0)
                    existing.Questions = exam.Questions;

                int index = Exams.IndexOf(existing);
                Exams[index] = exam;
                if (SelectedExam?.Id == exam.Id)
                    SelectedExam = exam;
            }
        });
    }

    private void PollExams()
    {
        if (_isNavigatingToExam || AppServices.CurrentUser == null || AppServices.CurrentUser.Role != UserRole.Student)
        {
            _pollTimer.Stop();
            return;
        }

        IsConnected = AppServices.TcpClient.IsConnected;
        RefreshPublishedExams();
    }

    private void RefreshPublishedExams()
    {
        var published = AppServices.Exams.GetAll().Where(e => e.IsPublished).DistinctBy(e => e.Id).ToList();

        // Yerel veritabanındaki yayınlanmış sınavları UI listesine ekle veya güncelle (TCP'den gelenleri ezmeden)
        foreach (var localExam in published)
        {
            var existing = Exams.FirstOrDefault(e => e.Id == localExam.Id);
            if (existing == null)
            {
                Exams.Add(localExam);
            }
            else
            {
                if (existing.IsStarted != localExam.IsStarted ||
                    existing.IsInstructorStarted != localExam.IsInstructorStarted ||
                    existing.IsPublished != localExam.IsPublished ||
                    existing.StartTime != localExam.StartTime ||
                    existing.EndTime != localExam.EndTime)
                {
                    localExam.Questions = existing.Questions;
                    int idx = Exams.IndexOf(existing);
                    Exams[idx] = localExam;
                }
            }
        }

        if (Exams.Count > 0 && SelectedExam == null)
            SelectedExam = Exams[0];
    }

    private bool HasStudentSubmitted(int examId)
    {
        var user = AppServices.CurrentUser;
        if (user == null) return false;
        return AppServices.Submissions.GetByExam(examId).Any(s => s.StudentId == user.Id);
    }

    private void TryStartExam(Exam exam)
    {
        if (_isNavigatingToExam) return;

        if (exam.IsInstructorStarted && !exam.IsStarted)
        {
            MessageBox.Show(
                "Bu sınav eğitmen tarafından başlatılacaktır. Lütfen eğitmenin sınavı başlatmasını bekleyin.",
                "Sınav Bekleniyor",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (HasStudentSubmitted(exam.Id))
        {
            MessageBox.Show(
                "Bu sınavı daha önce tamamladınız.",
                "Sınav",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var now = DateTime.Now;
        if (!exam.IsStarted && TimeSpan.TryParse(exam.StartTime, out var startTs))
        {
            var startDt = now.Date.Add(startTs);
            if (now < startDt)
            {
                MessageBox.Show(
                    $"Sınav henüz başlamadı.\nBaşlangıç Saati: {exam.StartTime}",
                    "Sınav Zamanı",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
        }

        var remaining = exam.CalculateRemainingTime(now);
        if (remaining <= TimeSpan.Zero)
        {
            MessageBox.Show(
                $"Bu sınavın süresi ({exam.StartTime} - {exam.EndTime}) sona ermiştir.",
                "Sınav Süresi Doldu",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var result = MessageBox.Show(
            $"'{exam.Title}' sınavına başlamak üzeresiniz.\n\n" +
            $"Sınav Süresi: {exam.DurationMinutes} Dakika\n" +
            $"Soru Sayısı: {exam.QuestionIds.Count}\n\n" +
            "Devam etmek ve sınavı başlatmak istiyor musunuz?",
            "Sınav Başlangıç Onayı",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
            return;

        _isNavigatingToExam = true;
        _pollTimer.Stop();
        AppServices.Client.ExamReceived -= OnExamReceivedFromNetwork;
        AppServices.TcpClient.ConnectionStateChanged -= OnConnectionStateChanged;
        _navigate(new ExamViewModel(exam, () => _navigate(new StudentHomeViewModel(_navigate))));
    }
}

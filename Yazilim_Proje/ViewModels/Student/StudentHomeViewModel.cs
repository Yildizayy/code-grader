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
/// Öğrenci ana ekranı ViewModel'i: eğitmen sunucusuna TCP bağlantısını kurar,
/// yayınlanan sınavları takip eder ve başlatma koşulları sağlandığında sınav ekranına geçer.
/// </summary>
public class StudentHomeViewModel : ObservableObject
{
    private readonly Action<ObservableObject> _navigate;
    private readonly DispatcherTimer _pollTimer;
    private readonly List<Exam> _allPublishedExams = new();
    private bool _isNavigatingToExam;

    public string StudentFullName => AppServices.CurrentUser?.FullName ?? "Öğrenci";

    public ObservableCollection<Exam> Exams { get; } = new();
    public ObservableCollection<Exam> ActiveExams { get; } = new();
    public ObservableCollection<Exam> ExpiredExams { get; } = new();

    private bool _isExpiredTabSelected;
    public bool IsExpiredTabSelected
    {
        get => _isExpiredTabSelected;
        set
        {
            if (Set(ref _isExpiredTabSelected, value))
            {
                OnPropertyChanged(nameof(IsActiveTabSelected));
                OnPropertyChanged(nameof(DisplayedExams));
                OnPropertyChanged(nameof(HasNoDisplayedExams));
                OnPropertyChanged(nameof(EmptyStateMessage));
            }
        }
    }

    public bool IsActiveTabSelected => !IsExpiredTabSelected;
    public ObservableCollection<Exam> DisplayedExams => IsExpiredTabSelected ? ExpiredExams : ActiveExams;
    public string ActiveTabText => $"Aktif ve Yayında Olanlar ({ActiveExams.Count})";
    public string ExpiredTabText => $"Süresi Geçenler ({ExpiredExams.Count})";
    public bool HasNoDisplayedExams => DisplayedExams.Count == 0;
    public string EmptyStateMessage => IsExpiredTabSelected
        ? "Süresi geçen sınav bulunmuyor."
        : "Aktif ve yayında olan sınav bulunmuyor.";

    private Exam? _selectedExam;
    public Exam? SelectedExam
    {
        get => _selectedExam;
        set => Set(ref _selectedExam, value);
    }

    // Yerel ağda bağlanılacak eğitmen bilgisayarının IP adresi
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
    public string ConnectionStatusColor => IsConnected ? "#2ECC71" : "#E74C3C";

    public ICommand StartCommand { get; }
    public ICommand StartExamCommand => StartCommand;
    public ICommand ConnectCommand { get; }
    public ICommand SelectActiveTabCommand { get; }
    public ICommand SelectExpiredTabCommand { get; }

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
        SelectActiveTabCommand = new RelayCommand(() => IsExpiredTabSelected = false);
        SelectExpiredTabCommand = new RelayCommand(() => IsExpiredTabSelected = true);

        AppServices.Client.ExamReceived += OnExamReceivedFromNetwork;
        AppServices.TcpClient.ConnectionStateChanged += OnConnectionStateChanged;

        RefreshPublishedExams();

        // Kayıtlı sunucu adresine otomatik bağlanmayı dener; kullanıcı isterse sonradan değiştirebilir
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
    /// Eğitmenden TCP üzerinden gelen sınavı yerel veritabanına işler ve arayüz listesini günceller.
    /// </summary>
    private void OnExamReceivedFromNetwork(Exam exam)
    {
        // Orijinal soru ve sınav Id'lerini koruyarak yerel önbelleğe yaz; böylece tekrar açılışta kaybolmaz
        try
        {
            AppServices.Exams.Update(exam);
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Ağdan gelen sınav yerel önbelleğe kaydedilirken uyarı: {ex.Message}");
        }

        // TCP dinleme olayı arka plan thread'inden geldiği için ObservableCollection güncellemesi Dispatcher'a taşınır
        System.Windows.Application.Current?.Dispatcher?.Invoke(() =>
        {
            UpsertPublishedExam(exam);
            SyncExamCollections();
            SelectedExam ??= exam;
            if (SelectedExam?.Id == exam.Id)
                SelectedExam = exam;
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

        // Veritabanından silinen veya yayından kaldırılan sınavları listeden düşür
        var publishedIds = published.Select(e => e.Id).ToHashSet();
        _allPublishedExams.RemoveAll(e => !publishedIds.Contains(e.Id));

        foreach (var localExam in published)
        {
            var existing = _allPublishedExams.FirstOrDefault(e => e.Id == localExam.Id);
            if (existing == null)
            {
                _allPublishedExams.Add(localExam);
            }
            else if (existing.IsStarted != localExam.IsStarted ||
                     existing.IsInstructorStarted != localExam.IsInstructorStarted ||
                     existing.IsPublished != localExam.IsPublished ||
                     existing.StartTime != localExam.StartTime ||
                     existing.EndTime != localExam.EndTime ||
                     existing.Title != localExam.Title ||
                     existing.DurationMinutes != localExam.DurationMinutes)
            {
                if ((localExam.Questions == null || localExam.Questions.Count == 0) && existing.Questions.Count > 0)
                    localExam.Questions = existing.Questions;

                int idx = _allPublishedExams.IndexOf(existing);
                _allPublishedExams[idx] = localExam;
            }
        }

        SyncExamCollections();

        if (DisplayedExams.Count > 0 && SelectedExam == null)
            SelectedExam = DisplayedExams[0];
    }

    private void UpsertPublishedExam(Exam exam)
    {
        var existing = _allPublishedExams.FirstOrDefault(e => e.Id == exam.Id);
        if (existing == null)
        {
            _allPublishedExams.Add(exam);
            return;
        }

        if ((exam.Questions == null || exam.Questions.Count == 0) && existing.Questions.Count > 0)
            exam.Questions = existing.Questions;

        int idx = _allPublishedExams.IndexOf(existing);
        _allPublishedExams[idx] = exam;
    }

    private void SyncExamCollections()
    {
        var active = _allPublishedExams.Where(e => !e.IsExpired).ToList();
        var expired = _allPublishedExams.Where(e => e.IsExpired).ToList();

        bool changed = SyncCollection(Exams, _allPublishedExams);
        bool activeChanged = SyncCollection(ActiveExams, active);
        bool expiredChanged = SyncCollection(ExpiredExams, expired);

        if (changed || activeChanged || expiredChanged)
        {
            OnPropertyChanged(nameof(ActiveTabText));
            OnPropertyChanged(nameof(ExpiredTabText));
            OnPropertyChanged(nameof(HasNoDisplayedExams));
        }
    }

    private static bool SyncCollection(ObservableCollection<Exam> target, List<Exam> source)
    {
        bool changed = false;

        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (source.All(s => s.Id != target[i].Id))
            {
                target.RemoveAt(i);
                changed = true;
            }
        }

        for (int i = 0; i < source.Count; i++)
        {
            var src = source[i];
            int existingIdx = -1;
            for (int j = 0; j < target.Count; j++)
            {
                if (target[j].Id == src.Id)
                {
                    existingIdx = j;
                    break;
                }
            }

            if (existingIdx < 0)
            {
                target.Insert(Math.Min(i, target.Count), src);
                changed = true;
            }
            else
            {
                if (!ReferenceEquals(target[existingIdx], src))
                {
                    target[existingIdx] = src;
                    changed = true;
                }

                if (existingIdx != i && i < target.Count)
                {
                    target.Move(existingIdx, i);
                    changed = true;
                }
            }
        }

        return changed;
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

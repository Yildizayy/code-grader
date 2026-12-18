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
public class StudentHomeViewModel : ObservableObject, IDisposable
{
    private readonly Action<ObservableObject> _navigate;
    private readonly DispatcherTimer _pollTimer;
    private readonly List<Exam> _allPublishedExams = new();
    private bool _isNavigatingToExam;
    private bool _disposed;

    public string StudentFullName => AppServices.CurrentUser?.FullName ?? "Öğrenci";

    public ObservableCollection<Exam> Exams { get; } = new();
    public ObservableCollection<Exam> ActiveExams { get; } = new();

    public ObservableCollection<Exam> DisplayedExams => ActiveExams;
    public string ActiveHeaderText => $"Aktif ve Yayında Olan Sınavlar ({ActiveExams.Count})";
    public bool HasNoDisplayedExams => ActiveExams.Count == 0;
    public string EmptyStateMessage => "Aktif ve yayında olan sınav bulunmuyor.";

    private Exam? _selectedExam;
    public Exam? SelectedExam
    {
        get => _selectedExam;
        set => Set(ref _selectedExam, value);
    }

    private ClientConnectionState _connectionState = AppServices.TcpClient.ConnectionState;
    public ClientConnectionState ConnectionState
    {
        get => _connectionState;
        set
        {
            if (Set(ref _connectionState, value))
            {
                OnPropertyChanged(nameof(IsConnected));
                OnPropertyChanged(nameof(ConnectionStatusText));
                OnPropertyChanged(nameof(ConnectionStatusColor));
            }
        }
    }

    public bool IsConnected => ConnectionState == ClientConnectionState.Connected;

    public string ConnectionStatusText => ConnectionState switch
    {
        ClientConnectionState.Connected => "Eğitmen Sunucusuna Bağlandı",
        ClientConnectionState.Searching => "Sunucu Aranıyor...",
        ClientConnectionState.Connecting => "Sunucuya Bağlanıyor...",
        ClientConnectionState.Reconnecting => "Yeniden Bağlanıyor...",
        _ => "Bağlantı Yok"
    };

    public string ConnectionStatusColor => ConnectionState switch
    {
        ClientConnectionState.Connected => "#15803D",
        ClientConnectionState.Searching => "#0284C7",
        ClientConnectionState.Connecting => "#0284C7",
        ClientConnectionState.Reconnecting => "#D97706",
        _ => "#DC2626"
    };

    private int _pendingCount = AppServices.TcpClient.PendingSubmissionCount;
    public int PendingCount
    {
        get => _pendingCount;
        set
        {
            if (Set(ref _pendingCount, value))
            {
                OnPropertyChanged(nameof(HasPendingSubmissions));
                OnPropertyChanged(nameof(PendingBadgeText));
            }
        }
    }

    public bool HasPendingSubmissions => PendingCount > 0;
    public string PendingBadgeText => $"Kuyrukta {PendingCount} Gönderim";

    private bool _isRefreshingConnection;
    public bool IsRefreshingConnection
    {
        get => _isRefreshingConnection;
        set
        {
            if (Set(ref _isRefreshingConnection, value))
            {
                OnPropertyChanged(nameof(RefreshButtonText));
            }
        }
    }

    public string RefreshButtonText => IsRefreshingConnection ? "Aranıyor..." : "Bağlantıyı Yenile";

    public ICommand StartCommand { get; }
    public ICommand StartExamCommand => StartCommand;
    public ICommand RefreshConnectionCommand { get; }
    public ICommand ConnectCommand => RefreshConnectionCommand;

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

        RefreshConnectionCommand = new RelayCommand(async () => await RefreshConnectionAsync(isManual: true));

        AppServices.Client.ExamReceived += OnExamReceivedFromNetwork;
        AppServices.TcpClient.DetailedStateChanged += OnDetailedStateChanged;
        AppServices.TcpClient.ExamEnded += OnExamEndedFromNetwork;
        AppServices.TcpClient.ExtraTimeAdded += OnExtraTimeAddedFromNetwork;
        AppServices.TcpClient.PendingCountChanged += OnPendingCountChanged;

        RefreshPublishedExams();

        // Yerel ağda eğitmen sunucusunu arka planda otomatik keşfet ve bağlan (IP girişi gerekmez)
        AppServices.TcpClient.StartAutoConnect();
        ConnectionState = AppServices.TcpClient.ConnectionState;

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pollTimer.Tick += (_, _) => PollExams();
        _pollTimer.Start();
    }

    private void OnDetailedStateChanged(ClientConnectionState state)
    {
        Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            ConnectionState = state;
        });
    }

    private void OnPendingCountChanged(int count)
    {
        Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            PendingCount = count;
        });
    }

    private void OnExamEndedFromNetwork(ExamEndDto endDto)
    {
        try
        {
            var localExam = AppServices.Exams.GetAll().FirstOrDefault(e => e.Id == endDto.ExamId);
            if (localExam != null)
            {
                localExam.IsStarted = false;
                localExam.ExamDate = DateTime.Today.ToString("yyyy-MM-dd");
                localExam.EndTime = DateTime.Now.ToString("HH:mm");
                AppServices.Exams.Update(localExam);
            }
        }
        catch { }

        Application.Current?.Dispatcher?.InvokeAsync(RefreshPublishedExams);
    }

    private void OnExtraTimeAddedFromNetwork(ExtraTimeDto dto)
    {
        try
        {
            var localExam = AppServices.Exams.GetAll().FirstOrDefault(e => e.Id == dto.ExamId);
            if (localExam != null)
            {
                if (!string.IsNullOrWhiteSpace(dto.NewExamDate))
                    localExam.ExamDate = dto.NewExamDate;
                if (!string.IsNullOrWhiteSpace(dto.NewEndTime))
                    localExam.EndTime = dto.NewEndTime;
                if (dto.NewDurationMinutes > 0)
                    localExam.DurationMinutes = dto.NewDurationMinutes;
                if (localExam.IsPublished)
                    localExam.IsStarted = true;

                AppServices.Exams.Update(localExam);
            }
        }
        catch { }

        Application.Current?.Dispatcher?.InvokeAsync(RefreshPublishedExams);
    }

    private async Task RefreshConnectionAsync(bool isManual = false)
    {
        if (IsRefreshingConnection)
            return;

        IsRefreshingConnection = true;
        try
        {
            bool connected = await AppServices.TcpClient.ConnectAutomaticallyAsync();
            ConnectionState = AppServices.TcpClient.ConnectionState;
            PendingCount = AppServices.TcpClient.PendingSubmissionCount;
            RefreshPublishedExams();

            if (isManual && !connected)
            {
                MessageBox.Show(
                    "Aynı yerel ağda aktif bir eğitmen sunucusu henüz bulunamadı.\n\n" +
                    "Lütfen şunları kontrol edin:\n" +
                    "1. Eğitmen bilgisayarında uygulamanın açık ve giriş yapılmış olduğundan emin olun.\n" +
                    "2. İki bilgisayarın aynı Wi-Fi / LAN / Hotspot ağına bağlı olduğunu doğrulayın.\n" +
                    "3. Sistem arka planda otomatik aramaya devam edecek ve sunucu açıldığında kendiliğinden bağlanacaktır.",
                    "Sunucu Aranıyor",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Otomatik sunucu bağlantısı yenilenirken hata: {ex.Message}");
        }
        finally
        {
            IsRefreshingConnection = false;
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
        System.Windows.Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            if (_disposed) return;
            UpsertPublishedExam(exam);
            SyncExamCollections();
            SelectedExam ??= exam;
            if (SelectedExam?.Id == exam.Id)
                SelectedExam = exam;
        });
    }

    private void PollExams()
    {
        if (_disposed || _isNavigatingToExam || AppServices.CurrentUser == null || AppServices.CurrentUser.Role != UserRole.Student)
        {
            _pollTimer.Stop();
            return;
        }

        ConnectionState = AppServices.TcpClient.ConnectionState;
        PendingCount = AppServices.TcpClient.PendingSubmissionCount;
        RefreshPublishedExams();
    }

    private void RefreshPublishedExams()
    {
        // Öğrenci ana panelinde yalnızca yayında olan ve süresi henüz dolmamış aktif sınavlar listelenir
        var published = AppServices.Exams.GetAll()
            .Where(e => e.IsPublished && !e.IsExpired)
            .DistinctBy(e => e.Id)
            .ToList();

        // Veritabanından silinen, yayından kaldırılan veya süresi dolan sınavları listeden düşür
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
                     existing.ExamDate != localExam.ExamDate ||
                     existing.AutoSubmitOnTimeout != localExam.AutoSubmitOnTimeout ||
                     existing.AutoEvaluateOnSubmit != localExam.AutoEvaluateOnSubmit ||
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
        if (!exam.IsPublished || exam.IsExpired)
        {
            _allPublishedExams.RemoveAll(e => e.Id == exam.Id);
            return;
        }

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
        var active = _allPublishedExams.Where(e => e.IsPublished && !e.IsExpired).ToList();

        bool changed = SyncCollection(Exams, active);
        bool activeChanged = SyncCollection(ActiveExams, active);

        if (changed || activeChanged)
        {
            OnPropertyChanged(nameof(ActiveHeaderText));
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
        if (exam.IsExpiredAt(now))
        {
            MessageBox.Show(
                $"Bu sınavın süresi ({exam.ExamDateDisplayText} {exam.StartTime} - {exam.EndTime}) sona ermiştir.",
                "Sınav Süresi Doldu",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            RefreshPublishedExams();
            return;
        }

        if (!exam.IsStarted && TimeSpan.TryParse(exam.StartTime, out var startTs))
        {
            DateTime baseDate = (!string.IsNullOrWhiteSpace(exam.ExamDate) && DateTime.TryParse(exam.ExamDate, out var parsedExamDate))
                ? parsedExamDate.Date
                : now.Date;
            var startDt = baseDate.Add(startTs);
            if (now < startDt)
            {
                MessageBox.Show(
                    $"Sınav henüz başlamadı.\nSınav Tarihi: {exam.ExamDateDisplayText}\nBaşlangıç Saati: {exam.StartTime}",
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
                $"Bu sınavın süresi ({exam.ExamDateDisplayText} {exam.StartTime} - {exam.EndTime}) sona ermiştir.",
                "Sınav Süresi Doldu",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            RefreshPublishedExams();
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
        Dispose();
        _navigate(new ExamViewModel(exam, () => _navigate(new StudentHomeViewModel(_navigate))));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pollTimer.Stop();
        AppServices.Client.ExamReceived -= OnExamReceivedFromNetwork;
        AppServices.TcpClient.DetailedStateChanged -= OnDetailedStateChanged;
        AppServices.TcpClient.ExamEnded -= OnExamEndedFromNetwork;
        AppServices.TcpClient.ExtraTimeAdded -= OnExtraTimeAddedFromNetwork;
        AppServices.TcpClient.PendingCountChanged -= OnPendingCountChanged;
    }
}

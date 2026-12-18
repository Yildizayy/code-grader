using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;
using ProgLab.ViewModels.Instructor;
using ProgLab.ViewModels.Student;

namespace ProgLab.ViewModels;

public class NavItem
{
    public string Title { get; init; } = "";
    public ICommand Command { get; init; } = null!;
}

/// <summary>Ana pencere ViewModel'i: kullanıcı rolüne göre sol menüyü kurar ve aktif ekranı yönetir.</summary>
public class MainViewModel : ObservableObject
{
    private ObservableObject? _current;

    public User User { get; }
    public string RoleLabel => User.Role == UserRole.Student ? "Öğrenci" : User.IsAdmin ? "Yönetici" : "Eğitmen";
    public string Header => $"{User.FullName} ({RoleLabel})";
    public ObservableCollection<NavItem> Menu { get; } = new();
    public ObservableObject? Current { get => _current; set => Set(ref _current, value); }
    public ICommand LogoutCommand { get; }

    private bool _isSidebarCollapsed;
    /// <summary>Sol menü daraltılmış mı? Daraltılınca yalnızca simgeler görünür, ekrana daha çok yer kalır.</summary>
    public bool IsSidebarCollapsed
    {
        get => _isSidebarCollapsed;
        set
        {
            if (Set(ref _isSidebarCollapsed, value))
                OnPropertyChanged(nameof(SidebarToggleToolTip));
        }
    }

    public string SidebarToggleToolTip => IsSidebarCollapsed ? "Menüyü genişlet" : "Menüyü daralt";
    public ICommand ToggleSidebarCommand { get; }

    public MainViewModel(User user, Action logout)
    {
        User = user;
        ToggleSidebarCommand = new RelayCommand(() => IsSidebarCollapsed = !IsSidebarCollapsed);
        LogoutCommand = new RelayCommand(() =>
        {
            if (IsBlockedByExam() || !ConfirmPendingLoss())
                return;

            (Current as IDisposable)?.Dispose();

            if (User.Role == UserRole.Student)
            {
                AppServices.TcpClient.ClearPendingSubmissions();
                AppServices.TcpClient.Disconnect();
            }
            else if (User.Role == UserRole.Instructor && !User.IsAdmin)
            {
                AppServices.TcpServer.Stop();
            }

            AppServices.Logs.Log($"Kullanıcı çıkış yaptı: {User.Username} ({User.FullName})");
            AppServices.CurrentUser = null;
            logout();
        });

        if (user.Role == UserRole.Instructor && user.IsAdmin)
        {
            // Yönetici sınav yürütmez: sunucu başlatılmaz, yalnızca tüm sistemin logları ve veritabanı incelenir
            AddMenu("Sistem Logları", () => new LogsViewModel());
            AddMenu("Veritabanı", () => new DatabaseViewerViewModel());
            AddMenu("Soru Yönetimi", () => new AdminQuestionsViewModel());
        }
        else if (user.Role == UserRole.Instructor)
        {
            // Eğitmen oturum açtığında TCP sunucusu ve UDP otomatik keşif yayını başlatılır
            try
            {
                _ = AppServices.Server.StartAsync(AppServices.DefaultPort);
            }
            catch (System.Net.Sockets.SocketException ex)
            {
                // Port başka bir programda (ör. aynı bilgisayarda açık ikinci bir LabRat) kullanımdaysa uygulama çökmesin
                AppServices.Logs.Log($"Eğitmen sunucusu başlatılamadı (Port {AppServices.DefaultPort}): {ex.Message}");
                MessageBox.Show(
                    $"Sınav sunucusu başlatılamadı: {AppServices.DefaultPort} portu başka bir program tarafından kullanılıyor.\n\n" +
                    "Bu bilgisayarda açık başka bir LabRat varsa kapatıp yeniden giriş yapın. O zamana kadar öğrenciler bu bilgisayara bağlanamaz; " +
                    "diğer ekranlar normal çalışır.",
                    "Sunucu Başlatılamadı", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            _ = Task.Run(AppServices.Verifier.EnqueueUnfinished);

            AddMenu("Soru Bankası", () => new QuestionBankViewModel());
            AddMenu("Sınavlar", () => new ExamManagerViewModel());
            AddMenu("Sonuçlar", () => new ResultsViewModel());
            AddMenu("Raporlar", () => new ReportsViewModel());
            AddMenu("Kod Karşılaştırma", () => new CodeComparisonViewModel());
            AddMenu("Sistem Logları", () => new LogsViewModel());
        }
        else
        {
            // Öğrenci oturum açtığında yerel ağdaki eğitmen sunucusunu arka planda otomatik aramaya başla
            // ve önceki oturumdan bağlantı açıksa yeni kullanıcının kimlik + tüm yerel öğrenci kayıtlarını hemen ilet
            AppServices.TcpClient.StartAutoConnect();
            if (AppServices.TcpClient.IsConnected)
            {
                _ = AppServices.TcpClient.ResyncCurrentAndLocalStudentsAsync();
            }
            AddMenu("Sınavlarım", () => new StudentHomeViewModel(Navigate));
        }

        if (Menu.Count > 0)
        {
            Menu[0].Command.Execute(null);
        }
    }

    public void Navigate(ObservableObject vm)
    {
        // Programatik yönlendirmelerde bile roller arası yetkisiz ekran geçişini engelle
        if (!IsAuthorized(vm))
        {
            AppServices.Logs.Log($"Yetkisiz ekran geçişi engellendi: '{User.Username}' (Rol: {UserRoleToTurkishConverter.ToTurkish(User.Role)}) -> '{vm.GetType().Name}'");
            return;
        }

        if (!ReferenceEquals(Current, vm))
        {
            (Current as IDisposable)?.Dispose();
            Current = vm;
        }
    }

    public bool IsAuthorized(ObservableObject vm)
    {
        if (User.Role == UserRole.Student)
        {
            if (vm is QuestionBankViewModel or ExamManagerViewModel or ResultsViewModel or LogsViewModel or DatabaseViewerViewModel or ReportsViewModel or CodeComparisonViewModel)
                return false;
        }
        else if (User.Role == UserRole.Instructor)
        {
            if (vm is StudentHomeViewModel or ExamViewModel)
                return false;
            if (vm is DatabaseViewerViewModel && !User.IsAdmin)
                return false;
            if (User.IsAdmin && vm is not (LogsViewModel or DatabaseViewerViewModel or AdminQuestionsViewModel))
                return false;
        }
        return true;
    }

    private void AddMenu(string title, Func<ObservableObject> factory)
        => Menu.Add(new NavItem { Title = title, Command = new RelayCommand(() =>
        {
            if (!IsBlockedByExam()) Navigate(factory());
        }) });

    /// <summary>Teslim edilmemiş sınav varken ekrandan çıkmak cevapları siler; önce teslim istenir.</summary>
    private bool IsBlockedByExam()
    {
        if (Current is not ExamViewModel { IsInProgress: true })
            return false;

        MessageBox.Show(
            "Sınavınız devam ediyor. Bu ekrandan ayrılırsanız cevaplarınız kaybolur.\n\n" +
            "Çıkmak için önce 'Sınavı Bitir ve Gönder' butonuyla sınavınızı teslim edin.",
            "Sınav Devam Ediyor", MessageBoxButton.OK, MessageBoxImage.Warning);
        return true;
    }

    private static bool ConfirmPendingLoss()
    {
        int pending = AppServices.TcpClient.PendingSubmissionCount;
        return pending == 0 || MessageBox.Show(
            $"Eğitmen sunucusuna henüz iletilememiş {pending} sınav gönderiminiz var. Şimdi çıkarsanız eğitmene ULAŞMAZ.\n\nYine de çıkmak istiyor musunuz?",
            "Gönderim Bekliyor", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    /// <summary>Pencere kapatılırken sorulur; false dönerse pencere açık kalır.</summary>
    public bool ConfirmClose()
    {
        if (Current is ExamViewModel { IsInProgress: true })
        {
            return MessageBox.Show(
                "Sınavınız devam ediyor ve henüz teslim edilmedi. Pencereyi kapatırsanız cevaplarınız KAYBOLUR.\n\nYine de kapatmak istiyor musunuz?",
                "Sınav Devam Ediyor", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        return ConfirmPendingLoss();
    }
}

using System.Collections.ObjectModel;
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
    public string Header => $"{User.FullName} ({(User.Role == UserRole.Instructor ? "Eğitmen" : "Öğrenci")})";
    public ObservableCollection<NavItem> Menu { get; } = new();
    public ObservableObject? Current { get => _current; set => Set(ref _current, value); }
    public ICommand LogoutCommand { get; }

    public MainViewModel(User user, Action logout)
    {
        User = user;
        LogoutCommand = new RelayCommand(() =>
        {
            (Current as IDisposable)?.Dispose();

            if (User.Role == UserRole.Student)
            {
                AppServices.TcpClient.ClearPendingSubmissions();
                AppServices.TcpClient.Disconnect();
            }
            else if (User.Role == UserRole.Instructor)
            {
                AppServices.TcpServer.Stop();
            }

            AppServices.Logs.Log($"Kullanıcı çıkış yaptı: {User.Username} ({User.FullName})");
            AppServices.CurrentUser = null;
            logout();
        });

        if (user.Role == UserRole.Instructor)
        {
            // Eğitmen oturum açtığında TCP sunucusu ve UDP otomatik keşif yayını başlatılır
            _ = AppServices.Server.StartAsync(AppServices.DefaultPort);

            AddMenu("Soru Bankası", () => new QuestionBankViewModel());
            AddMenu("Sınavlar", () => new ExamManagerViewModel());
            AddMenu("Sonuçlar", () => new ResultsViewModel());
            AddMenu("Raporlar", () => new ReportsViewModel());
            AddMenu("Kod Karşılaştırma", () => new CodeComparisonViewModel());
            AddMenu("Sistem Logları", () => new LogsViewModel());
            AddMenu("Veritabanı", () => new DatabaseViewerViewModel());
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
        }
        return true;
    }

    private void AddMenu(string title, Func<ObservableObject> factory)
        => Menu.Add(new NavItem { Title = title, Command = new RelayCommand(() => Navigate(factory())) });
}

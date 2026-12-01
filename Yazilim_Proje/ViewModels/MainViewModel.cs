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
            if (User.Role == UserRole.Student)
            {
                AppServices.TcpClient.Disconnect();
            }

            AppServices.Logs.Log($"Kullanıcı çıkış yaptı: {User.Username} ({User.FullName})");
            AppServices.CurrentUser = null;
            logout();
        });

        if (user.Role == UserRole.Instructor)
        {
            // Eğitmen oturum açtığında öğrencilerden gelen bağlantıları kabul etmek için TCP sunucusu başlatılır
            _ = AppServices.Server.StartAsync(AppServices.DefaultPort);

            AddMenu("Soru Bankası", () => new QuestionBankViewModel());
            AddMenu("Sınavlar", () => new ExamManagerViewModel());
            AddMenu("Sonuçlar", () => new ResultsViewModel());
            AddMenu("Sistem Logları", () => new LogsViewModel());
            AddMenu("Veritabanı", () => new DatabaseViewerViewModel());
        }
        else
        {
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
            AppServices.Logs.Log($"Yetkisiz ekran geçişi engellendi: '{User.Username}' (Rol: {User.Role}) -> '{vm.GetType().Name}'");
            return;
        }

        Current = vm;
    }

    public bool IsAuthorized(ObservableObject vm)
    {
        if (User.Role == UserRole.Student)
        {
            if (vm is QuestionBankViewModel or ExamManagerViewModel or ResultsViewModel or LogsViewModel or DatabaseViewerViewModel)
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

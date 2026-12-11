using System.Collections.ObjectModel;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;
using ProgLab.ViewModels.Instructor;
using ProgLab.ViewModels.Student;

namespace ProgLab.ViewModels;

public class NavItem : ObservableObject
{
    private bool _isSelected;

    public string Title { get; init; } = "";
    public string Icon { get; init; } = "";
    public ICommand Command { get; init; } = null!;

    /// <summary>Kenar menüsünde aktif sayfayı vurgulamak için.</summary>
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

/// <summary>Ana kabuk: role göre sol menüyü kurar, içerik alanını değiştirir.</summary>
public class MainViewModel : ObservableObject
{
    private ObservableObject? _current;

    public User User { get; }
    public string Header => $"{User.FullName} ({RoleText})";
    public string RoleText => User.Role == UserRole.Instructor ? "Eğitmen" : "Öğrenci";
    public string Initials => string.Concat((User.FullName ?? "?")
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpper(p[0])));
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
            // Eğitmen oturum açtığında TCP sunucusunu arka planda başlat
            _ = AppServices.Server.StartAsync(AppServices.DefaultPort);

            AddMenu("Soru Bankası", "📚", () => new QuestionBankViewModel());
            AddMenu("Sınavlar", "📝", () => new ExamManagerViewModel());
            AddMenu("Sonuçlar", "📊", () => new ResultsViewModel());
            AddMenu("Raporlar", "📈", () => new ReportsViewModel());
            AddMenu("Kod Karşılaştırma", "🔍", () => new CodeComparisonViewModel());
            AddMenu("Sistem Logları", "🧾", () => new LogsViewModel());
        }
        else
        {
            AddMenu("Sınavlarım", "🎓", () => new StudentHomeViewModel(Navigate));
        }

        if (Menu.Count > 0)
        {
            Menu[0].Command.Execute(null);
        }
    }

    public void Navigate(ObservableObject vm)
    {
        // ROL KONTROLÜ: Öğrenci eğitmen ekranlarına, eğitmen öğrenci ekranlarına erişemez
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
            // Öğrenci eğitmen ekranlarına erişemez
            if (vm is QuestionBankViewModel or ExamManagerViewModel or ResultsViewModel or LogsViewModel or ReportsViewModel or CodeComparisonViewModel)
                return false;
        }
        else if (User.Role == UserRole.Instructor)
        {
            // Eğitmen öğrenci sınav ekranlarına doğrudan erişemez
            if (vm is StudentHomeViewModel or ExamViewModel)
                return false;
        }
        return true;
    }

    private void AddMenu(string title, string icon, Func<ObservableObject> factory)
    {
        NavItem item = null!;
        item = new NavItem
        {
            Title = title,
            Icon = icon,
            Command = new RelayCommand(() =>
            {
                Navigate(factory());
                foreach (var m in Menu) m.IsSelected = ReferenceEquals(m, item);
            })
        };
        Menu.Add(item);
    }
}

using System.Collections.ObjectModel;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.ViewModels.Instructor;
using ProgLab.ViewModels.Student;

namespace ProgLab.ViewModels;

public class NavItem
{
    public string Title { get; init; } = "";
    public ICommand Command { get; init; } = null!;
}

/// <summary>Ana kabuk: role göre sol menüyü kurar, içerik alanını değiştirir.</summary>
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
        LogoutCommand = new RelayCommand(logout);

        if (user.Role == UserRole.Instructor)
        {
            AddMenu("Soru Bankası", () => new QuestionBankViewModel());
            AddMenu("Sınavlar", () => new ExamManagerViewModel());
            AddMenu("Sonuçlar", () => new ResultsViewModel());
            // TODO(Kişi 1): "Loglar" ekranı (final)
        }
        else
        {
            AddMenu("Sınavlarım", () => new StudentHomeViewModel(Navigate));
        }

        Menu[0].Command.Execute(null);
    }

    public void Navigate(ObservableObject vm) => Current = vm;

    private void AddMenu(string title, Func<ObservableObject> factory)
        => Menu.Add(new NavItem { Title = title, Command = new RelayCommand(() => Navigate(factory())) });
}

using System.Collections.ObjectModel;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

// KİŞİ 3: Sonuç listesi. TODO(Kişi 3): sınıf ortalaması, grafikler, karmaşıklık karşılaştırması (final).
public class ResultsViewModel : ObservableObject
{
    public ObservableCollection<Submission> Submissions { get; } = new();
    public ICommand RefreshCommand { get; }

    public ResultsViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Sonuçlar ekranına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        RefreshCommand = new RelayCommand(Reload);
        Reload();
    }

    private void Reload()
    {
        Submissions.Clear();
        foreach (var s in AppServices.Submissions.GetAll()) Submissions.Add(s);
    }
}
